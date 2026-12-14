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
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                // 1. Brza provera broja čvorova i postojanja izolovanog ostrva (stepen 0).
                const string checkQuery = @"
                    MATCH (o:Ostrvo {nivo: $nivo})
                    OPTIONAL MATCH (o)-[r:POVEZAN_MOSTOM]-(:Ostrvo {nivo: $nivo})
                    WITH o.id AS id, count(r) AS deg
                    WITH collect({id: id, deg: deg}) AS nodesInfo
                    RETURN size(nodesInfo) AS totalNodes,
                        any(x IN nodesInfo WHERE x.deg = 0) AS hasIsolated,
                        [x IN nodesInfo | x.id] AS nodeIds";

                var checkCursor = await tx.RunAsync(checkQuery, new { nivo = nazivNivoa });
                if (!await checkCursor.FetchAsync())
                    return new List<int>();

                int totalNodes = checkCursor.Current["totalNodes"].As<int>();
                bool hasIsolated = checkCursor.Current["hasIsolated"].As<bool>();
                var nodeIds = checkCursor.Current["nodeIds"].As<List<object>>()
                    .Select(Convert.ToInt32)
                    .OrderBy(id => id)
                    .ToList();

                if (totalNodes == 0) return new List<int>();
                if (totalNodes == 1) return new List<int> { nodeIds[0] };
                if (hasIsolated) return new List<int>();

                // 2. Tražimo putanju dužine totalNodes - 1 i odbacujemo svaku gde se čvor ponovi.
                int targetLength = totalNodes - 1;
                string pathQuery = $@"
                    MATCH path = (start:Ostrvo {{nivo: $nivo}})-[:POVEZAN_MOSTOM*{targetLength}..{targetLength}]-(end:Ostrvo {{nivo: $nivo}})
                    WHERE all(node IN nodes(path) WHERE node.nivo = $nivo)
                    WITH [nd IN nodes(path) | nd.id] AS ids
                    WHERE size(ids) = {totalNodes}
                    AND all(i IN range(0, size(ids) - 1) WHERE
                            none(j IN range(0, size(ids) - 1) WHERE i <> j AND ids[i] = ids[j]))
                    RETURN ids AS putanja
                    LIMIT 1";

                var cursor = await tx.RunAsync(pathQuery, new { nivo = nazivNivoa });
                if (await cursor.FetchAsync())
                {
                    return cursor.Current["putanja"].As<List<object>>()
                        .Select(Convert.ToInt32)
                        .ToList();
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

                // duzina je već validirana u [3, brojOstrva], pa je bezbedno umetnuti u raspon relacije.
                string query = $@"
                    MATCH path = (start:Ostrvo {{nivo: $nivo}})-[:POVEZAN_MOSTOM*{duzina}..{duzina}]-(start)
                    WITH nodes(path) AS pathNodes
                    WHERE all(node IN pathNodes WHERE node.nivo = $nivo)
                    WITH pathNodes[0..-1] AS cycleNodes
                    WITH cycleNodes,
                        reduce(ids = [], node IN cycleNodes |
                            CASE WHEN node.id IN ids THEN ids ELSE ids + node.id END) AS uniqueIds
                    WHERE size(uniqueIds) = $duzina
                    AND cycleNodes[0].id = reduce(minId = uniqueIds[0], id IN uniqueIds |
                        CASE WHEN id < minId THEN id ELSE minId END)
                    AND cycleNodes[1].id < cycleNodes[size(cycleNodes) - 1].id
                    RETURN [node IN cycleNodes | node.id] AS ciklus
                    LIMIT $limit";

                var cursor = await tx.RunAsync(query, new { nivo = nazivNivoa, duzina, limit });
                var ciklusi = new List<List<int>>();
                while (await cursor.FetchAsync())
                {
                    cancellationToken.ThrowIfCancellationRequested();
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

                // maksimalnoKoraka je već ograničeno na [0, brojOstrva - 1], pa se ubacuje direktno u šablon.
                string query = $@"
                    MATCH (start:Ostrvo {{nivo: $nivo, id: $pocetak}})
                    MATCH (end:Ostrvo {{nivo: $nivo, id: $kraj}})
                    MATCH path = shortestPath((start)-[:POVEZAN_MOSTOM*0..{maksimalnoKoraka}]-(end))
                    WHERE all(node IN nodes(path) WHERE node.nivo = $nivo)
                    RETURN [node IN nodes(path) | node.id] AS putanja, length(path) AS koraci";

                var cursor = await tx.RunAsync(query, new
                {
                    nivo = nazivNivoa,
                    pocetak = pocetakId,
                    kraj = krajId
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
            // Neo4j koristi indeks ostrvo_nivo_idx za brz pronalazak čvorova nivoa, a zatim preko
            // OPTIONAL MATCH vraća susedstvo za svako ostrvo (uključujući i izolovana ostrva bez veza).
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

                    // collect(DISTINCT neighbor.id) u Neo4j-u može sadržati null kada nema suseda (OPTIONAL MATCH).
                    var susedi = cursor.Current["susedi"].As<List<object>>()
                        .Where(s => s is not null)
                        .Select(s => Convert.ToInt32(s))
                        .ToHashSet();

                    susedstva[id] = susedi;
                }

                // Ako u nivou nema ostrva, odmah vraćamo prazne liste bez nepotrebnog obilaska.
                if (susedstva.Count == 0)
                {
                    return new ConnectedComponentsResponse(new List<int>(), new List<int>());
                }

                // BFS formira svaku povezanu komponentu jednom; sortiranje ključeva daje deterministički redosled.
                var poseceni = new HashSet<int>();
                var komponente = new List<List<int>>();
                foreach (int pocetak in susedstva.Keys.OrderBy(id => id))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!poseceni.Add(pocetak)) continue;

                    var komponenta = new List<int>();
                    var red = new Queue<int>();
                    red.Enqueue(pocetak);

                    while (red.Count > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int trenutni = red.Dequeue();
                        komponenta.Add(trenutni);

                        // Bezbedan pristup mapi susedstva sprečava KeyNotFoundException ako čvor nije u rečniku.
                        if (!susedstva.TryGetValue(trenutni, out var susediTrenutnog)) continue;

                        foreach (int sused in susediTrenutnog)
                        {
                            if (poseceni.Add(sused))
                            {
                                red.Enqueue(sused);
                            }
                        }
                    }

                    komponenta.Sort();
                    komponente.Add(komponenta);
                }

                // Najveća komponenta bira se po broju čvorova, a pri istom broju po najmanjem ID-ju prvog čvora.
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
            // Stepen čvora u neusmerenom grafu mostova je ukupan broj relacija POVEZAN_MOSTOM;
            // indeks ostrvo_nivo_idx ubrzava početni pronalazak čvorova za dati nivo,
            // a OPTIONAL MATCH čuva i izolovana ostrva (stepen 0) u agregaciji.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                const string query = @"
                    MATCH (island:Ostrvo {nivo: $nivo})
                    OPTIONAL MATCH (island)-[veza:POVEZAN_MOSTOM]-(neighbor:Ostrvo {nivo: $nivo})
                    WITH island.id AS id, count(veza) AS stepen
                    WITH max(stepen) AS najveciStepen,
                        collect({id: id, stepen: stepen}) AS stepeni
                    RETURN coalesce(najveciStepen, 0) AS stepen,
                        [stavka IN stepeni WHERE stavka.stepen = najveciStepen | stavka.id] AS ostrva";

                var cursor = await tx.RunAsync(query, new { nivo = nazivNivoa });
                if (!await cursor.FetchAsync())
                {
                    return new MaximumDegreeResponse(0, new List<int>());
                }

                cancellationToken.ThrowIfCancellationRequested();
                int stepen = cursor.Current["stepen"].As<int>();

                // Sortiramo ID-jeve u aplikaciji kako bi rezultat uvek bio deterministički uređen.
                var ostrva = cursor.Current["ostrva"].As<List<object>>()
                    .Where(x => x is not null)
                    .Select(x => Convert.ToInt32(x))
                    .OrderBy(id => id)
                    .ToList();

                return new MaximumDegreeResponse(stepen, ostrva);
            });
        }
    }
}