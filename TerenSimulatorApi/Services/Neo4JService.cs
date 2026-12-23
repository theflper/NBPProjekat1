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
                // Brza provera broja čvorova i postojanja izolovanog ostrva (stepen 0)
                // ako postoji sigurno ne postoji Hamiltonov put 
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

                // Tražimo putanju dužine totalNodes - 1 i odbacujemo svaku gde se čvor ponovi.
                int targetLength = totalNodes - 1;
                string pathQuery = $@"
                    //nadji putanje dužine targetLength što je definisano sa POVEZAN_MOSTOM*{targetLength}..{targetLength}
                    //range je podešen sa {targetLength}..{targetLength} što znači da tražimo tačno targetLength relacija u putanji
                    MATCH path = (start:Ostrvo {{nivo: $nivo}})-[:POVEZAN_MOSTOM*{targetLength}..{targetLength}]-(end:Ostrvo {{nivo: $nivo}})
                    WHERE all(node IN nodes(path) WHERE node.nivo = $nivo)
                    WITH [nd IN nodes(path) | nd.id] AS ids
                    WHERE size(ids) = {totalNodes}
                    // Ključna provera da u putanji nema duplikata 
                    // tj. ne postoji par indeksa i i j gde su oni razliciti a ids[i] == ids[j]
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
            //limit je podešen na 10 u script.js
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
                    //odseci poslednji cvor jer je isti kao prvi cvor pa je provera kraca
                    WITH pathNodes[0..-1] AS cycleNodes
                    WITH cycleNodes,
                    //reduce funkcija napravi praznu listu i dodaj cvor ako vec nije u listi
                    //na kraju proveri duzinu liste da li je duzina kao ciklus
                        reduce(ids = [], node IN cycleNodes |
                            CASE WHEN node.id IN ids THEN ids ELSE ids + node.id END) AS uniqueIds
                    WHERE size(uniqueIds) = $duzina
                    //ostaje samo ciklus koji kreće sa čvorom sa najmanjim id-em
                    AND cycleNodes[0].id = reduce(minId = uniqueIds[0], id IN uniqueIds |
                        CASE WHEN id < minId THEN id ELSE minId END)
                    //da se ne bi pamtila 2 pamti se samo onaj gde je drugi cvor sa manjim od-em
                    //primer ciklus je 1-2-4 i 1-4-2 pa se pamti samo 1-2-4 jer je 2 < 4
                    AND cycleNodes[1].id < cycleNodes[size(cycleNodes) - 1].id
                    //svaki ciklus je jedna lista ID-jeva ostrva, a LIMIT ograničava broj vraćenih ciklusa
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
                    // ovde je prostija provera jer se gledaju cvorovi u putanji 
                    // a ne lista ID-eva kao za Hamiltonov put ili cikluse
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
            /*
            * ALTERNATIVNI / PRETHODNI PRISTUP (PUNI CYPHER UPIT U JEDNOM PROLAZU):
            * MATCH (n:Ostrvo {nivo: $nivo})
            * MATCH (n)-[:POVEZAN_MOSTOM*0..]-(m:Ostrvo {nivo: $nivo})
            * WITH n.id AS nodeId, collect(DISTINCT m.id) AS reachableIds
            * WITH nodeId, reduce(minId = reachableIds[0], x IN reachableIds |
            *     CASE WHEN x < minId THEN x ELSE minId END) AS compRoot
            * WITH compRoot, collect(DISTINCT nodeId) AS componentNodes
            * WITH collect({root: compRoot, nodes: componentNodes}) AS components
            * WITH components,
            *      [c IN components | size(c.nodes)] AS sizes
            * WITH components,
            *      CASE WHEN size(sizes) = 0 THEN 0
            *           ELSE reduce(maxS = sizes[0], s IN sizes | CASE WHEN s > maxS THEN s ELSE maxS END)
            *      END AS maxSize
            * WITH components, maxSize,
            *      [c IN components WHERE size(c.nodes) = maxSize] AS largestCandidates
            * WITH components,
            *      CASE WHEN size(largestCandidates) = 0 THEN []
            *           ELSE reduce(best = largestCandidates[0], cand IN largestCandidates |
            *               CASE WHEN cand.root < best.root THEN cand ELSE best END).nodes
            *      END AS largestComponent,
            *      [c IN components | c.nodes] AS allComponents
            * RETURN largestComponent AS najvecaKomponenta,
            *        [x IN reduce(all = [], lst IN allComponents | all + lst)
            *         WHERE NOT x IN largestComponent] AS nepovezanaOstrva
            *
            * HIBRIDNI PRISTUP (TRENUTNO AKTIVAN):
            * Prvim Cypher upitom odvajamo čvorove stepena 0 u set za van, a zatim za preostale
            * čvorove pokrećemo Cypher upit dostižnosti (*0..) od neobiđenog čvora, čuvamo
            * trenutnu najveću komponentu, a ostale vraćamo kao zasebne komponente sortirane
            * opadajuće po broju ostrva.
            */

            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Prvi Cypher upit izdvaja ostrva stepena 0 i ostrva sa vezama kao 2 liste.
                const string initQuery = @"
                    MATCH (o:Ostrvo {nivo: $nivo})
                    OPTIONAL MATCH (o)-[r:POVEZAN_MOSTOM]-(:Ostrvo {nivo: $nivo})
                    WITH o.id AS id, count(r) AS deg
                    RETURN [x IN collect({id: id, deg: deg}) WHERE x.deg = 0 | x.id] AS izolovana,
                        [x IN collect({id: id, deg: deg}) WHERE x.deg > 0 | x.id] AS povezana";

                var initCursor = await tx.RunAsync(initQuery, new { nivo = nazivNivoa });
                if (!await initCursor.FetchAsync())
                {
                    return new ConnectedComponentsResponse(
                        new List<int>(),
                        new List<int>(),
                        new List<List<int>>());
                }

                // Ostrva stepena 0 odmah idu u set za van (svako kao komponenta veličine 1).
                var izolovana = (initCursor.Current["izolovana"].As<List<object>?>() ?? new List<object>())
                    .Where(x => x is not null)
                    .Select(x => Convert.ToInt32(x))
                    .OrderBy(id => id)
                    .ToList();

                // Preostala ostrva (stepen >= 1) koja obilazimo preko Cypher dostižnosti.
                var preostala = (initCursor.Current["povezana"].As<List<object>?>() ?? new List<object>())
                    .Where(x => x is not null)
                    .Select(x => Convert.ToInt32(x))
                    .OrderBy(id => id)
                    .ToHashSet();

                List<int>? trenutnaNajveca = null;
                var ostaleKomponente = new List<List<int>>();

                foreach (int isoId in izolovana)
                {
                    ostaleKomponente.Add(new List<int> { isoId });
                }

                // Cypher upit dostižnosti koji oriverava do kojih sve ostrva možemo da dođemo počevši od nekog čvora:
                // nalazi sva ostrva dostižna iz zadatog početnog čvora $startId.
                const string reachQuery = @"
                    MATCH (start:Ostrvo {nivo: $nivo, id: $startId})
                    MATCH (start)-[:POVEZAN_MOSTOM*0..]-(reach:Ostrvo {nivo: $nivo})
                    RETURN DISTINCT reach.id AS id
                    ORDER BY id";
                //Dok ne obiđemo sva ostrva koja imaju veze
                //pokrećemo Cypher upit dostižnosti od neobiđenog čvora
                while (preostala.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int startId = preostala.Min();

                    var reachCursor = await tx.RunAsync(reachQuery, new { nivo = nazivNivoa, startId });
                    var komponenta = new List<int>();
                    while (await reachCursor.FetchAsync())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        komponenta.Add(reachCursor.Current["id"].As<int>());
                    }

                    komponenta.Sort();

                    foreach (int nodeId in komponenta)
                    {
                        preostala.Remove(nodeId);
                    }

                    // Ako je pronađena nova najveća komponenta, prethodna najveća prelazi u ostale.
                    if (trenutnaNajveca is null)
                    {
                        trenutnaNajveca = komponenta;
                    }
                    else if (komponenta.Count > trenutnaNajveca.Count ||
                            (komponenta.Count == trenutnaNajveca.Count && komponenta[0] < trenutnaNajveca[0]))
                    {
                        ostaleKomponente.Add(trenutnaNajveca);
                        trenutnaNajveca = komponenta;
                    }
                    else
                    {
                        ostaleKomponente.Add(komponenta);
                    }
                }
                // Ako nijedno ostrvo nema mostove, prvo izolovano ostrvo (veličine 1) postaje najveća komponenta.
                if (trenutnaNajveca is null)
                {
                    if (ostaleKomponente.Count > 0)
                    {
                        trenutnaNajveca = ostaleKomponente[0];
                        ostaleKomponente.RemoveAt(0);
                    }
                    else
                    {
                        trenutnaNajveca = new List<int>();
                    }
                }

                // Ostale komponente sortiramo opadajuće po broju ostrva (pa po najmanjem ID-ju unutar komponente).
                var sortiraneOstale = ostaleKomponente
                    .OrderByDescending(k => k.Count)
                    .ThenBy(k => k[0])
                    .ToList();

                var svaOstrvaVanNajvece = sortiraneOstale
                    .SelectMany(k => k)
                    .OrderBy(id => id)
                    .ToList();

                return new ConnectedComponentsResponse(trenutnaNajveca, svaOstrvaVanNajvece, sortiraneOstale);
            });
        }

        public async Task<MaximumDegreeResponse> PronadjiNajveciStepenAsync(
            string nazivNivoa,
            CancellationToken cancellationToken)
        {
            // Koristimo MATCH na relaciju POVEZAN_MOSTOM: ako nijedno ostrvo nema vezu,
            // maksimalni stepen je 0, pa sva ostrva u nivou imaju stepen 0.
            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                const string query = @"
                    MATCH (island:Ostrvo {nivo: $nivo})-[veza:POVEZAN_MOSTOM]-(neighbor:Ostrvo {nivo: $nivo})
                    WITH island.id AS id, count(veza) AS stepen
                    WITH max(stepen) AS najveciStepen,
                        collect({id: id, stepen: stepen}) AS stepeni
                    RETURN najveciStepen AS stepen,
                        [stavka IN stepeni WHERE stavka.stepen = najveciStepen | stavka.id] AS ostrva";

                var cursor = await tx.RunAsync(query, new { nivo = nazivNivoa });
                if (await cursor.FetchAsync())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var stepenVal = cursor.Current["stepen"];
                    var ostrvaVal = cursor.Current["ostrva"];

                    if (stepenVal is not null)
                    {
                        int stepen = Convert.ToInt32(stepenVal);
                        if (stepen > 0)
                        {
                            var ostrva = (ostrvaVal as IEnumerable<object> ?? Array.Empty<object>())
                                .Where(x => x is not null)
                                .Select(x => Convert.ToInt32(x))
                                .OrderBy(id => id)
                                .ToList();

                            return new MaximumDegreeResponse(stepen, ostrva);
                        }
                    }
                }

                // Nijedna veza nije pronađena u nivou: najveći stepen je 0, a sva ostrva nivoa imaju stepen 0.
                cancellationToken.ThrowIfCancellationRequested();
                var allIslandsCursor = await tx.RunAsync(
                    "MATCH (o:Ostrvo {nivo: $nivo}) RETURN o.id AS id ORDER BY id",
                    new { nivo = nazivNivoa });

                var svaOstrva = new List<int>();
                while (await allIslandsCursor.FetchAsync())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    svaOstrva.Add(Convert.ToInt32(allIslandsCursor.Current["id"]));
                }

                return new MaximumDegreeResponse(0, svaOstrva);
            });
        }
        public async Task<ReachabilityByLevelsResponse> PronadjiDostiznostPoNivoimaAsync(
            string nazivNivoa,
            int pocetakId,
            int maksimalnoKoraka,
            CancellationToken cancellationToken)
        {
            /*
            neo4j Cypher upit u jednom prolazu, stara ideja dosta spor
            putevi su dubine 10 u upitu samo demonstrativno jer je to max
            - MATCH (start:Ostrvo {nivo: $nivo, id: $pocetakId})
            - MATCH path = (start)-[:POVEZAN_MOSTOM*1..10]-(cilj:Ostrvo {nivo: $nivo})
            - WHERE cilj.id <> start.id
            -   AND all(node IN nodes(path) WHERE node.nivo = $nivo)
            -   AND length(path) <= $maxKoraka
            - WITH cilj.id AS id, min(length(path)) AS distanca
            - WITH distanca, collect(DISTINCT id) AS ids
            - ORDER BY distanca ASC
            - UNWIND range(1, $maxKoraka) AS korak
            - OPTIONAL MATCH (d:Ostrvo {nivo: $nivo})
            - RETURN distanca, ids
            */
            int limitDubine = Math.Clamp(maksimalnoKoraka, 1, 10);

            using var session = _driver.AsyncSession(c => c.WithDatabase("neo4j"));
            return await session.ExecuteReadAsync(async tx =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Provera da početno ostrvo postoji u datom nivou.
                var startCursor = await tx.RunAsync(
                    "MATCH (o:Ostrvo {nivo: $nivo, id: $id}) RETURN count(o) AS cnt",
                    new { nivo = nazivNivoa, id = pocetakId });

                if (!await startCursor.FetchAsync() || Convert.ToInt32(startCursor.Current["cnt"]) == 0)
                {
                    return new ReachabilityByLevelsResponse(pocetakId, limitDubine, new List<List<int>>());
                }

                var posecena = new HashSet<int> { pocetakId };
                var trenutniNivo = new List<int> { pocetakId };
                var nivoiRezultata = new List<List<int>>();

                const string neighborsQuery = @"
                    UNWIND $frontier AS id
                    MATCH (:Ostrvo {nivo: $nivo, id: id})-[:POVEZAN_MOSTOM]-(sused:Ostrvo {nivo: $nivo})
                    RETURN DISTINCT sused.id AS id";

                for (int dubina = 1; dubina <= limitDubine; dubina++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (trenutniNivo.Count == 0) break;

                    var cursor = await tx.RunAsync(neighborsQuery, new
                    {
                        nivo = nazivNivoa,
                        frontier = trenutniNivo
                    });

                    var sledeciNivo = new List<int>();
                    while (await cursor.FetchAsync())
                    {
                        int susedId = Convert.ToInt32(cursor.Current["id"]);
                        if (posecena.Add(susedId))
                        {
                            sledeciNivo.Add(susedId);
                        }
                    }

                    sledeciNivo.Sort();
                    if (sledeciNivo.Count == 0) break;

                    nivoiRezultata.Add(sledeciNivo);
                    trenutniNivo = sledeciNivo;
                }

                return new ReachabilityByLevelsResponse(pocetakId, limitDubine, nivoiRezultata);
            });
        }
    }
}