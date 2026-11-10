using Neo4j.Driver;
using TerenSimulatorApi.Models;

namespace TerenSimulatorApi.Services
{
    public sealed class Neo4jService : INeo4jService
    {
        private readonly IDriver _driver;

        public Neo4jService(IConfiguration config)
        {
            // Povezivanje se konfiguriše kroz Neo4j:Uri, Neo4j:User i Neo4j:Password.
            // IDriver je deljen između poziva; sesija se otvara zasebno za svaku operaciju.
            string uri = config["Neo4j:Uri"] ?? "neo4j://localhost:7687";
            string user = config["Neo4j:User"] ?? "neo4j";
            string pass = config["Neo4j:Password"] ?? "graf1234";
            _driver = GraphDatabase.Driver(uri, AuthTokens.Basic(user, pass));
        }

        public async Task SnimiGrafZaNivoAsync(string nazivNivoa, List<Ostrvo> ostrva, List<VezaMosta> veze)
        {
            // Graf nivoa čuvamo u bazi neo4j. Sve izmene su u jednoj write transakciji:
            // uklanjamo staru verziju, pa kreiramo ostrva i veze iz novih podataka.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            await session.ExecuteWriteAsync(async tx =>
            {
                // DETACH DELETE uklanja i postojeće veze ostrva da ne ostanu viseće relacije.
                // Parametri se prosleđuju odvojeno od Cypher upita, umesto interpolacije teksta.
                await tx.RunAsync("MATCH (o:Ostrvo {nivo: $naziv}) DETACH DELETE o", new { naziv = nazivNivoa });

                if (ostrva.Count > 0)
                {
                    // UNWIND pretvara prosleđenu listu ID-jeva u čvorove sa oznakom Ostrvo.
                    await tx.RunAsync(
                        "UNWIND $idJevi AS id CREATE (:Ostrvo {nivo: $nivo, id: id})",
                        new { nivo = nazivNivoa, idJevi = ostrva.Select(o => o.Id).ToArray() });
                }

                if (veze.Count > 0)
                {
                    // Veza se kreira samo ako oba krajnja ostrva postoje u istom nivou.
                    var vezeZaUpis = veze.Select(v => new { v.Ostrvo1Id, v.Ostrvo2Id }).ToArray();
                    await tx.RunAsync(
                        @"UNWIND $veze AS veza
                          MATCH (o1:Ostrvo {nivo: $nivo, id: veza.Ostrvo1Id})
                          MATCH (o2:Ostrvo {nivo: $nivo, id: veza.Ostrvo2Id})
                          CREATE (o1)-[:POVEZAN_MOSTOM]->(o2)",
                        new { nivo = nazivNivoa, veze = vezeZaUpis });
                }
            });
        }

        public async Task ObrisiGrafZaNivoAsync(string nazivNivoa)
        {
            // Briše sve čvorove nivoa i njihove relacije, u write transakciji.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            await session.ExecuteWriteAsync(async tx =>
            {
                await tx.RunAsync(
                    "MATCH (o:Ostrvo {nivo: $naziv}) DETACH DELETE o",
                    new { naziv = nazivNivoa });
            });
        }

        public async Task<GraphIslandListResponse> UcitajIdOstrvaAsync(
            string nazivNivoa,
            CancellationToken cancellationToken)
        {
            // Čitanje koristi read transakciju; identifikatori se vraćaju sortirani radi stabilnog rezultata.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cursor = await tx.RunAsync(
                    "MATCH (o:Ostrvo {nivo: $nivo}) RETURN o.id AS id ORDER BY id",
                    new { nivo = nazivNivoa });
                var idOstrva = new List<int>();
                while (await cursor.FetchAsync())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    idOstrva.Add(cursor.Current["id"].As<int>());
                }

                return new GraphIslandListResponse(idOstrva);
            });
        }

        public async Task<List<int>> PronadjiHamiltonovPutAsync(string nazivNivoa)
        {
            // Ovaj upit traži u grafu put dužine brojOstrva - 1 koji posećuje svako ostrvo tačno jednom.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                string query = @"
                    MATCH (o:Ostrvo {nivo: $nivo})
                    WITH count(o) as totalNodes
                    MATCH path = (start:Ostrvo {nivo: $nivo})-[r:POVEZAN_MOSTOM*]-(end:Ostrvo {nivo: $nivo})
                    WHERE length(path) = totalNodes - 1
                    WITH path, nodes(path) as nodesInPath, totalNodes
                    UNWIND nodesInPath as node
                    WITH path, totalNodes, collect(DISTINCT node) as uniqueNodes
                    WHERE size(uniqueNodes) = totalNodes
                    RETURN [nd IN nodes(path) | nd.id] as putanja
                    LIMIT 1";

                var cursor = await tx.RunAsync(query, new { nivo = nazivNivoa });
                if (await cursor.FetchAsync())
                {
                    var putanjaList = cursor.Current["putanja"].As<List<object>>();
                    return putanjaList.Select(x => Convert.ToInt32(x)).ToList();
                }
                return new List<int>();
            });
        }

        public async Task<CycleSearchResponse> PronadjiCikluseAsync(
            string nazivNivoa,
            int duzina,
            int limit,
            CancellationToken cancellationToken)
        {
            // Broj čvorova se proverava unapred kako bi se nemoguća dužina odbila bez pretrage puteva.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var countCursor = await tx.RunAsync(
                    "MATCH (o:Ostrvo {nivo: $nivo}) RETURN count(o) AS broj",
                    new { nivo = nazivNivoa });
                await countCursor.FetchAsync();
                int brojOstrva = countCursor.Current["broj"].As<int>();

                if (duzina < 3 || duzina > brojOstrva)
                {
                    return new CycleSearchResponse(duzina, limit, new List<List<int>>());
                }

                // Upit ograničava cikluse na nivo, uklanja duplikate i koristi uslove za
                // kanonski početni čvor/smer, da se isti ciklus ne vrati u više zapisa.
                const string query = @"
                    MATCH path = (start:Ostrvo {nivo: $nivo})-[:POVEZAN_MOSTOM*3..]-(start)
                    WITH path, nodes(path) AS pathNodes
                    WHERE length(path) = $duzina
                      AND all(node IN pathNodes WHERE node.nivo = $nivo)
                    WITH pathNodes,
                         reduce(ids = [], node IN pathNodes |
                             CASE WHEN node.id IN ids THEN ids ELSE ids + node.id END) AS uniqueIds
                    WHERE size(uniqueIds) = $duzina
                      AND pathNodes[0].id = reduce(minId = uniqueIds[0], id IN uniqueIds |
                          CASE WHEN id < minId THEN id ELSE minId END)
                      AND pathNodes[1].id < pathNodes[size(pathNodes) - 2].id
                    RETURN [node IN pathNodes | node.id] AS ciklus
                    LIMIT $limit";

                var cursor = await tx.RunAsync(query, new { nivo = nazivNivoa, duzina, limit });
                var ciklusi = new List<List<int>>();
                while (await cursor.FetchAsync())
                {
                    ciklusi.Add(cursor.Current["ciklus"].As<List<object>>()
                        .Select(Convert.ToInt32)
                        .ToList());
                }

                return new CycleSearchResponse(duzina, limit, ciklusi);
            });
        }

        public async Task<ShortestPathResponse> PronadjiNajkraciPutAsync(
            string nazivNivoa,
            int pocetakId,
            int krajId,
            int? trazeniMaksimum,
            CancellationToken cancellationToken)
        {
            // Maksimalna dužina puta ograničena je brojem čvorova nivoa i opcionim zahtevom klijenta.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var countCursor = await tx.RunAsync(
                    "MATCH (o:Ostrvo {nivo: $nivo}) RETURN count(o) AS broj",
                    new { nivo = nazivNivoa });
                await countCursor.FetchAsync();
                int brojOstrva = countCursor.Current["broj"].As<int>();
                int dinamičkiMaksimum = Math.Max(0, brojOstrva - 1);
                int maksimalnoKoraka = Math.Clamp(trazeniMaksimum ?? dinamičkiMaksimum, 0, dinamičkiMaksimum);

                // shortestPath traži najkraću putanju između ID-jeva u istom nivou;
                // ako nema odgovarajuće putanje, odgovor sadrži null za putanju i broj koraka.
                const string query = @"
                    MATCH (start:Ostrvo {nivo: $nivo, id: $pocetak})
                    MATCH (end:Ostrvo {nivo: $nivo, id: $kraj})
                    MATCH path = shortestPath((start)-[:POVEZAN_MOSTOM*0..]-(end))
                    WHERE length(path) <= $maksimalnoKoraka
                      AND all(node IN nodes(path) WHERE node.nivo = $nivo)
                    RETURN [node IN nodes(path) | node.id] AS putanja, length(path) AS koraci";

                var cursor = await tx.RunAsync(query, new
                {
                    nivo = nazivNivoa,
                    pocetak = pocetakId,
                    kraj = krajId,
                    maksimalnoKoraka
                });

                if (!await cursor.FetchAsync())
                {
                    return new ShortestPathResponse(brojOstrva, maksimalnoKoraka, null, null);
                }

                var putanja = cursor.Current["putanja"].As<List<object>>()
                    .Select(Convert.ToInt32)
                    .ToList();
                int koraci = cursor.Current["koraci"].As<int>();
                return new ShortestPathResponse(brojOstrva, maksimalnoKoraka, putanja, koraci);
            });
        }

        public async Task<ConnectedComponentsResponse> PronadjiPovezaneKomponenteAsync(
            string nazivNivoa,
            CancellationToken cancellationToken)
        {
            // Neo4j vraća susedstvo; komponente se zatim obilaze u aplikaciji BFS-om.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                const string query = @"
                    MATCH (island:Ostrvo {nivo: $nivo})
                    OPTIONAL MATCH (island)-[:POVEZAN_MOSTOM]-(neighbor:Ostrvo {nivo: $nivo})
                    RETURN island.id AS id, collect(DISTINCT neighbor.id) AS susedi";

                var cursor = await tx.RunAsync(query, new { nivo = nazivNivoa });
                var susedstva = new Dictionary<int, HashSet<int>>();
                while (await cursor.FetchAsync())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int id = cursor.Current["id"].As<int>();
                    var susedi = cursor.Current["susedi"].As<List<object>>();
                    susedstva[id] = susedi.Select(Convert.ToInt32).ToHashSet();
                }

                // BFS formira svaku komponentu jednom; bira se najveća, a ostala ostrva se označavaju kao nepovezana.
                var poseceni = new HashSet<int>();
                var komponente = new List<List<int>>();
                foreach (int pocetak in susedstva.Keys.OrderBy(id => id))
                {
                    if (!poseceni.Add(pocetak)) continue;

                    var komponenta = new List<int>();
                    var red = new Queue<int>();
                    red.Enqueue(pocetak);
                    while (red.Count > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int trenutni = red.Dequeue();
                        komponenta.Add(trenutni);
                        foreach (int sused in susedstva[trenutni])
                        {
                            if (poseceni.Add(sused)) red.Enqueue(sused);
                        }
                    }

                    komponenta.Sort();
                    komponente.Add(komponenta);
                }

                var najvecaKomponenta = komponente
                    .OrderByDescending(komponenta => komponenta.Count)
                    .ThenBy(komponenta => komponenta[0])
                    .FirstOrDefault() ?? new List<int>();
                var idNajveceKomponente = najvecaKomponenta.ToHashSet();
                var nepovezanaOstrva = susedstva.Keys
                    .Where(id => !idNajveceKomponente.Contains(id))
                    .OrderBy(id => id)
                    .ToList();

                return new ConnectedComponentsResponse(najvecaKomponenta, nepovezanaOstrva);
            });
        }

        public async Task<MaximumDegreeResponse> PronadjiNajveciStepenAsync(
            string nazivNivoa,
            CancellationToken cancellationToken)
        {
            // Stepen je broj relacija ostrva; OPTIONAL MATCH uključuje i izolovana ostrva sa stepenom nula.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                const string query = @"
                    MATCH (island:Ostrvo {nivo: $nivo})
                    OPTIONAL MATCH (island)-[veza:POVEZAN_MOSTOM]-(neighbor:Ostrvo {nivo: $nivo})
                    WITH island.id AS id, count(veza) AS stepen
                    WITH max(stepen) AS najvećiStepen,
                         collect({id: id, stepen: stepen}) AS stepeni
                    RETURN najvećiStepen AS stepen,
                           [stavka IN stepeni WHERE stavka.stepen = najvećiStepen | stavka.id] AS ostrva";

                var cursor = await tx.RunAsync(query, new { nivo = nazivNivoa });
                if (!await cursor.FetchAsync())
                {
                    return new MaximumDegreeResponse(0, new List<int>());
                }

                int stepen = cursor.Current["stepen"].As<int>();
                var ostrva = cursor.Current["ostrva"].As<List<object>>()
                    .Select(Convert.ToInt32)
                    .OrderBy(id => id)
                    .ToList();
                return new MaximumDegreeResponse(stepen, ostrva);
            });
        }
    }
}