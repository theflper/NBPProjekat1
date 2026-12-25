using StackExchange.Redis;
using System.Text.Json;
using System.Text;
using TerenSimulatorApi.Models;

namespace TerenSimulatorApi.Services
{
    public class RedisService
    {
        private readonly ConnectionMultiplexer _redis;
        private const string LevelIndexKey = "nivoi:index";
        private const string LevelBackupIndexKey = "nivoi:backup:index";
        private static readonly TimeSpan LevelBackupLifetime = TimeSpan.FromMinutes(1);
        private const string PartIndexKey = "delovi:index";
        private const string RecentPartsKey = "delovi:skorasnji";
        private readonly SemaphoreSlim _levelIndexLock = new(1, 1);
        private bool _levelIndexInitialized;

        private sealed class LevelBackupStorage
        {
            public string Id { get; set; } = string.Empty;
            public string Naziv { get; set; } = string.Empty;
            public DateTimeOffset Sacuvan { get; set; }
            public string PodaciJson { get; set; } = string.Empty;
        }

        public RedisService(IConfiguration config)
        {
            // Adresa Redis servera dolazi iz ConnectionStrings:Redis; lokalni podrazumevani server je localhost:6379.
            string connStr = config.GetConnectionString("Redis") ?? "localhost:6379";
            _redis = ConnectionMultiplexer.Connect(connStr);
        }

        // Vraća logičku Redis bazu (podrazumevano DB 0); ConnectionMultiplexer se deli kroz servis.
        public IDatabase GetDb() => _redis.GetDatabase();

        // Pomoćna unutrašnja klasa koja osigurava da se u Redis-u čuva byte[] (bit-pakovano)
        private class RedisGridStorage
        {
            public int Sirina { get; set; }
            public int Visina { get; set; }
            public byte[] GridBitMemorija { get; set; } = Array.Empty<byte>();
            public List<Ostrvo> Ostrva { get; set; } = new();
            public List<VezaMosta> Veze { get; set; } = new();

            public static RedisGridStorage FromPodaciGrida(PodaciGrida data)
            {
                // Ručno pakujemo int[] iz PodaciGrida u byte[] za Redis
                int ukupnoCelija = data.Sirina * data.Visina;
                int velicinaBajtova = (ukupnoCelija + 3) / 4;
                byte[] bajtovi = new byte[velicinaBajtova];

                if (data.GridBitMemorija != null)
                {
                    for (int i = 0; i < data.GridBitMemorija.Length && i < ukupnoCelija; i++)
                    {
                        int indeksBajta = i / 4;
                        int pozicijaBitova = (i % 4) * 2;
                        byte stanje = (byte)(data.GridBitMemorija[i] & 0b11);
                        bajtovi[indeksBajta] |= (byte)(stanje << pozicijaBitova);
                    }
                }

                return new RedisGridStorage
                {
                    Sirina = data.Sirina,
                    Visina = data.Visina,
                    GridBitMemorija = bajtovi,
                    Ostrva = data.Ostrva,
                    Veze = data.Veze
                };
            }

            public PodaciGrida ToPodaciGrida()
            {
                // Raspakujemo byte[] iz Redisa nazad u int[] za aplikaciju i frontend
                int ukupnoCelija = Sirina * Visina;
                int[] celije = new int[ukupnoCelija];

                for (int i = 0; i < ukupnoCelija; i++)
                {
                    int indeksBajta = i / 4;
                    int pozicijaBitova = (i % 4) * 2;
                    if (GridBitMemorija != null && indeksBajta < GridBitMemorija.Length)
                    {
                        celije[i] = (GridBitMemorija[indeksBajta] >> pozicijaBitova) & 0b11;
                    }
                }

                return new PodaciGrida
                {
                    Sirina = Sirina,
                    Visina = Visina,
                    GridBitMemorija = celije,
                    Ostrva = Ostrva,
                    Veze = Veze
                };
            }
        }

        public async Task<string?> SnimiNivoAsync(string naziv, PodaciGrida data)
        {
            var db = GetDb();
            // Ako ključ već postoji, čuva se njegova prethodna vrednost kao privremena kopija pre zamene.
            RedisValue previousJson = await db.StringGetAsync(LevelKey(naziv));
            string? backupId = null;
            if (!previousJson.IsNullOrEmpty)
            {
                backupId = await ArhivirajNivoAsync(db, naziv, previousJson.ToString());
            }

            var storageModel = RedisGridStorage.FromPodaciGrida(data);
            string json = JsonSerializer.Serialize(storageModel);
            // Glavni nivo nema TTL: ostaje u Redis-u dok se eksplicitno ne obriše ili dok Redis ne ukloni podatke.
            await db.StringSetAsync(LevelKey(naziv), json);
            // Zaseban sortirani indeks služi za prikaz naziva i rangiranje po vremenu poslednjeg čuvanja.
            await db.SortedSetAddAsync(LevelIndexKey, naziv, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            return backupId;
        }

        public async Task<PodaciGrida?> UcitajNivoAsync(string naziv)
        {
            var db = GetDb();
            // Nivo je JSON vrednost pod ključem nivo:{naziv}; nepostojeći ključ znači da nivo nije sačuvan.
            string? json = await db.StringGetAsync(LevelKey(naziv));
            if (string.IsNullOrEmpty(json)) return null;

            try
            {
                var storageModel = JsonSerializer.Deserialize<RedisGridStorage>(json);
                return storageModel?.ToPodaciGrida();
            }
            catch
            {
                return null;
            }
        }

        public async Task<List<string>> UcitajNaziveNivoaAsync(string pretraga = "")
        {
            var db = GetDb();
            // Indeks može nedostajati kod starijih zapisa; po potrebi se rekonstruiše iz ključeva nivo:*.
            await EnsureLevelIndexAsync(db);

            // Bez filtera se čita 10 najskorije ažuriranih naziva; sa filterom se čitaju svi pa filtriraju.
            var nazivi = await db.SortedSetRangeByRankAsync(
                LevelIndexKey,
                0,
                string.IsNullOrWhiteSpace(pretraga) ? 9 : -1,
                Order.Descending);
            string trimmedSearch = pretraga.Trim();
            return nazivi.Select(naziv => naziv.ToString())
                .Where(naziv => string.IsNullOrWhiteSpace(trimmedSearch) ||
                    naziv.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public async Task<List<NivoBackupResponse>> UcitajNivoBackupoveAsync()
        {
            var db = GetDb();
            // Backup ključevi imaju Redis TTL, ali sortirani indeks nema; uklanjamo stare reference radi održavanja indeksa.
            long cutoff = DateTimeOffset.UtcNow.Subtract(LevelBackupLifetime).ToUnixTimeMilliseconds();
            RedisValue[] expiredIds = await db.SortedSetRangeByScoreAsync(
                LevelBackupIndexKey, double.NegativeInfinity, cutoff);
            if (expiredIds.Length > 0)
            {
                await Task.WhenAll(expiredIds.Select(id => db.KeyDeleteAsync(BackupKey(id.ToString()))));
                await db.SortedSetRemoveAsync(LevelBackupIndexKey, expiredIds);
            }

            // Indeks je sortiran po vremenu nastanka; za svaki ID učitava se sadržaj zasebnog backup ključa.
            RedisValue[] ids = await db.SortedSetRangeByRankAsync(
                LevelBackupIndexKey, 0, -1, Order.Descending);
            var results = await Task.WhenAll(ids.Select(async id =>
            {
                string? json = await db.StringGetAsync(BackupKey(id.ToString()));
                if (string.IsNullOrEmpty(json))
                {
                    // TTL može isteći pre čišćenja indeksa, zato se uklanja i napušteni ID.
                    await db.SortedSetRemoveAsync(LevelBackupIndexKey, id);
                    return null;
                }

                var backup = JsonSerializer.Deserialize<LevelBackupStorage>(json);
                return backup is null
                    ? throw new InvalidOperationException($"Redis rezervna kopija '{id}' nije ispravna.")
                    : new NivoBackupResponse(backup.Id, backup.Naziv, backup.Sacuvan);
            }));
            return results.Where(result => result is not null).Select(result => result!).ToList();
        }

        public async Task<NivoBackupDetaljiResponse?> UcitajNivoBackupAsync(string id)
        {
            var db = GetDb();
            // Sadržaj kopije može već biti istekao po TTL-u, čak i ako njen ID još postoji u indeksu.
            string? json = await db.StringGetAsync(BackupKey(id));
            if (string.IsNullOrEmpty(json)) return null;

            var backup = JsonSerializer.Deserialize<LevelBackupStorage>(json)
                ?? throw new InvalidOperationException($"Redis rezervna kopija '{id}' nije ispravna.");
            var storageModel = JsonSerializer.Deserialize<RedisGridStorage>(backup.PodaciJson)
                ?? throw new InvalidOperationException($"Podaci rezervne kopije '{id}' nisu ispravni.");
            return new NivoBackupDetaljiResponse(
                backup.Id, backup.Naziv, backup.Sacuvan, storageModel.ToPodaciGrida());
        }

        public async Task<NivoBackupDetaljiResponse?> SacuvajKopijuBackupaAsync(string id, string naziv)
        {
            // Kopiranje prvo učitava privremenu kopiju, a zatim snima podatke kao običan, trajan nivo.
            var backup = await UcitajNivoBackupAsync(id);
            if (backup is null) return null;

            await SnimiNivoAsync(naziv, backup.Podaci);
            return backup with { Naziv = naziv };
        }

        public async Task<bool> OdbaciNivoBackupAsync(string id)
        {
            var db = GetDb();
            // Brišu se i sadržaj kopije i njen indeksni zapis; rezultat pokazuje da li je ključ sadržaja postojao.
            bool obrisan = await db.KeyDeleteAsync(BackupKey(id));
            await db.SortedSetRemoveAsync(LevelBackupIndexKey, id);
            return obrisan;
        }

        public async Task<bool> ObrisiNivoAsync(string naziv)
        {
            var db = GetDb();
            // Briše se samo postojeći nivo; pre brisanja se njegova trenutna vrednost arhivira na jedan minut.
            RedisValue json = await db.StringGetAsync(LevelKey(naziv));
            if (json.IsNullOrEmpty) return false;

            await ArhivirajNivoAsync(db, naziv, json.ToString());
            // Podaci i indeks su zasebni ključevi, pa se moraju ukloniti oba.
            await db.KeyDeleteAsync(LevelKey(naziv));
            await db.SortedSetRemoveAsync(LevelIndexKey, naziv);
            return true;
        }

        private static async Task<string> ArhivirajNivoAsync(
            IDatabase db,
            string naziv,
            string podaciJson)
        {
            string id = Guid.NewGuid().ToString("N");
            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var backup = new LevelBackupStorage
            {
                Id = id,
                Naziv = naziv,
                Sacuvan = DateTimeOffset.FromUnixTimeMilliseconds(timestamp),
                PodaciJson = podaciJson
            };
            // Sadržaj kopije automatski ističe posle LevelBackupLifetime (1 min); indeksni zapis se čisti pri čitanju.
            await db.StringSetAsync(
                BackupKey(id),
                JsonSerializer.Serialize(backup),
                LevelBackupLifetime);
            // Score je Unix vreme kreiranja, kojim se kopije sortiraju; ovaj indeksni ključ sam po sebi nema TTL.
            await db.SortedSetAddAsync(LevelBackupIndexKey, id, timestamp);
            return id;
        }

        // Šema ključeva: nivo:{naziv} čuva podatke, a nivoi:backup:{id} čuva privremenu kopiju.
        private static RedisKey LevelKey(string naziv) => $"nivo:{naziv}";
        private static RedisKey BackupKey(string id) => $"nivoi:backup:{id}";

        private async Task EnsureLevelIndexAsync(IDatabase db)
        {
            if (_levelIndexInitialized) return;
            await _levelIndexLock.WaitAsync();
            try
            {
                if (_levelIndexInitialized) return;
                var legacyEntries = new List<SortedSetEntry>();
                // Rekonstrukcija indeksnog sorted seta zahteva skeniranje ključeva na svakom povezanom Redis endpoint-u.
                foreach (var endpoint in _redis.GetEndPoints())
                {
                    var server = _redis.GetServer(endpoint);
                    if (!server.IsConnected) continue;

                    await foreach (var key in server.KeysAsync(
                        database: db.Database,
                        pattern: "nivo:*",
                        pageSize: 500))
                    {
                        string imeKljuča = key.ToString();
                        if (imeKljuča.StartsWith("nivo:", StringComparison.Ordinal))
                        {
                            string naziv = imeKljuča[5..];
                            legacyEntries.Add(new SortedSetEntry(naziv, 0));
                        }
                    }
                }
                if (legacyEntries.Count > 0)
                {
                    // When.NotExists čuva postojeće vremenske rangove; za stare ključeve koji nemaju rang koristi se 0.
                    var indexTasks = legacyEntries.Select(entry =>
                        db.SortedSetAddAsync(LevelIndexKey, entry.Element, entry.Score, When.NotExists));
                    await Task.WhenAll(indexTasks);
                }
                _levelIndexInitialized = true;
            }
            finally
            {
                _levelIndexLock.Release();
            }
        }

        public async Task SacuvajDeoAsync(DeoTerenaDto deo)
        {
            byte[] packed = UpakujDeo(deo);
            // Normalizovano ime obezbeđuje da pretraga i upis koriste isti Redis ključ bez obzira na velika/mala slova.
            string normalizedName = deo.Naziv.Trim().ToUpperInvariant();
            RedisKey deoKey = PartKey(normalizedName);
            var db = GetDb();
            // Hash čuva naziv za prikaz i binarno upakovane podatke; zapis se prepisuje ako deo istog imena već postoji.
            await db.HashSetAsync(deoKey, new HashEntry[]
            {
                new("naziv", deo.Naziv.Trim()),
                new("podaci", packed)
            });
            // Indeks prati vreme poslednjeg upisa i omogućava sortiranu pretragu delova.
            await db.SortedSetAddAsync(PartIndexKey, normalizedName, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public async Task<List<DeoTerenaDto>> PretraziDeloveAsync(string pretraga = "")
        {
            string trimmedSearch = pretraga.Trim();
            if (string.IsNullOrWhiteSpace(trimmedSearch))
                return new List<DeoTerenaDto>();

            var db = GetDb();

           //poziv za pretragu u redisu
            SortedSetEntry[] entries = await db.SortedSetRangeByRankWithScoresAsync(
                PartIndexKey, 0, -1, Order.Descending);

            // Filtriranje u C# prvo prefiks, pa podniz
            var matchingEntries = entries
                .Where(e =>
                {
                    string name = e.Element.ToString();
                    return name.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase);
                })
                .OrderByDescending(e => e.Score)
                .ToList();

            if (matchingEntries.Count == 0)
                return new List<DeoTerenaDto>();

            //Batch / pipeline čitanje hash-eva umesto N odvojenih mrežnih rundi
            return await UcitajDeloveBatchAsync(
                db,
                matchingEntries.Select(e => e.Element.ToString()).ToList());
        }

        public async Task<List<DeoTerenaDto>> UcitajSkorasnjeDeloveAsync()
        {
            var db = GetDb();
            RedisValue[] names = await db.SortedSetRangeByRankAsync(
                RecentPartsKey, 0, 4, Order.Descending);

            if (names.Length == 0)
                return new List<DeoTerenaDto>();

            return await UcitajDeloveBatchAsync(
                db,
                names.Select(n => n.ToString()).ToList());
        }
        private async Task<List<DeoTerenaDto>> UcitajDeloveBatchAsync(
            IDatabase db,
            List<string> normalizedNames)
        {
            IBatch batch = db.CreateBatch();
            var getTasks = new Task<RedisValue[]>[normalizedNames.Count];

            for (int i = 0; i < normalizedNames.Count; i++)
            {
                getTasks[i] = batch.HashGetAsync(
                    PartKey(normalizedNames[i]),
                    new RedisValue[] { "naziv", "podaci" });
            }

            batch.Execute();
            RedisValue[][] allValues = await Task.WhenAll(getTasks);

            var rezultat = new List<DeoTerenaDto>(normalizedNames.Count);
            for (int i = 0; i < normalizedNames.Count; i++)
            {
                RedisValue[] values = allValues[i];
                if (values.Length != 2 || values[0].IsNullOrEmpty || values[1].IsNullOrEmpty)
                    continue;

                byte[] packed = (byte[]?)values[1] ?? Array.Empty<byte>();
                if (!RaspakujDeo(packed, out int sirina, out int visina, out int[] grid))
                {
                    throw new InvalidOperationException(
                        $"Redis zapis dela '{normalizedNames[i]}' je neispravan.");
                }

                rezultat.Add(new DeoTerenaDto
                {
                    Naziv = values[0].ToString(),
                    Sirina = sirina,
                    Visina = visina,
                    GridBitMemorija = grid
                });
            }

            return rezultat;
        }

        public async Task<bool> ZabeleziKoriscenjeDelaAsync(string naziv)
        {
            string normalizedName = naziv.Trim().ToUpperInvariant();
            var db = GetDb();
            // Ne dodajemo u listu skorašnjih korišćenja deo koji nije sačuvan u bazi.
            if (!await db.KeyExistsAsync(PartKey(normalizedName))) return false;

            // Score je vreme korišćenja; lista se održava na najviše pet elemenata.
            await db.SortedSetAddAsync(
                RecentPartsKey,
                normalizedName,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            long count = await db.SortedSetLengthAsync(RecentPartsKey);
            if (count > 5)
            {
                await db.SortedSetRemoveRangeByRankAsync(RecentPartsKey, 0, count - 6);
            }
            return true;
        }

        private async Task<DeoTerenaDto?> UcitajDeoAsync(string normalizedName)
        {
            var db = GetDb();
            // Hash čuva polja "naziv" i "podaci"; nedostajući/nepotpuni hash tretira se kao nepostojeći zapis.
            RedisValue[] values = await db.HashGetAsync(
                PartKey(normalizedName), new RedisValue[] { "naziv", "podaci" });
            if (values.Length != 2 || values[0].IsNullOrEmpty || values[1].IsNullOrEmpty)
            {
                return null;
            }

            byte[] packed = (byte[]?)values[1] ?? Array.Empty<byte>();
            if (!RaspakujDeo(packed, out int sirina, out int visina, out int[] grid))
            {
                throw new InvalidOperationException($"Redis zapis dela '{normalizedName}' je neispravan.");
            }

            return new DeoTerenaDto
            {
                Naziv = values[0].ToString(),
                Sirina = sirina,
                Visina = visina,
                GridBitMemorija = grid
            };
        }

        private static RedisKey PartKey(string normalizedName)
        {
            // Base64URL kodira ime u siguran deo ključa; isto normalizovano ime daje isti ključ.
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(normalizedName))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return $"deo:{encoded}";
        }

        private static byte[] UpakujDeo(DeoTerenaDto deo)
        {
            byte[] packedGrid = new PodaciGrida
            {
                Sirina = deo.Sirina,
                Visina = deo.Visina,
                GridBitMemorija = deo.GridBitMemorija
            }.ToByteArray();
            byte[] packed = new byte[packedGrid.Length + 1];
            packed[0] = (byte)((deo.Sirina - 1) | ((deo.Visina - 1) << 3));
            packedGrid.CopyTo(packed, 1);
            return packed;
        }

        private static bool RaspakujDeo(byte[] packed, out int sirina, out int visina, out int[] grid)
        {
            sirina = 0;
            visina = 0;
            grid = Array.Empty<int>();
            if (packed.Length == 0) return false;

            sirina = (packed[0] & 0b111) + 1;
            visina = ((packed[0] >> 3) & 0b111) + 1;
            if (sirina is < 4 or > 6 || visina is < 4 or > 6 ||
                packed.Length != 1 + (sirina * visina + 3) / 4)
            {
                return false;
            }

            grid = PodaciGrida.FromByteArray(packed[1..], sirina, visina);
            return true;
        }

        // Undo/redo su Redis liste odvojene po ID-u istorije; svaki stek zadržava najviše 20 stanja.
        private static string UndoKey(string istorijaId) => $"istorija:{istorijaId}:undo";
        private static string RedoKey(string istorijaId) => $"istorija:{istorijaId}:redo";

        public async Task SacuvajUndoAsync(string istorijaId, PodaciGrida data)
        {
            var db = GetDb();
            var storageModel = RedisGridStorage.FromPodaciGrida(data);
            string json = JsonSerializer.Serialize(storageModel);

            string undoKey = UndoKey(istorijaId);
            // Novo undo stanje ide na početak liste; trim uklanja starije stavke van opsega 0..19.
            await db.ListLeftPushAsync(undoKey, json);
            await db.ListTrimAsync(undoKey, 0, 19);
            // Svaka nova izmena poništava redo istoriju, jer više ne pripada trenutnoj grani izmena.
            await db.KeyDeleteAsync(RedoKey(istorijaId));
        }

        public async Task<PodaciGrida?> PopUndoAsync(string istorijaId, PodaciGrida trenutnoStanje)
        {
            var db = GetDb();
            // Pop uklanja najnovije undo stanje; ako ga nema, nema šta da se vrati.
            string? prethodnoJson = await db.ListLeftPopAsync(UndoKey(istorijaId));
            if (string.IsNullOrEmpty(prethodnoJson)) return null;

            // Trenutno stanje prebacujemo na redo stek, uz isto ograničenje od 20 unosa.
            var trenutnoStorage = RedisGridStorage.FromPodaciGrida(trenutnoStanje);
            string redoKey = RedoKey(istorijaId);
            await db.ListLeftPushAsync(redoKey, JsonSerializer.Serialize(trenutnoStorage));
            await db.ListTrimAsync(redoKey, 0, 19);

            var prethodnoStorage = JsonSerializer.Deserialize<RedisGridStorage>(prethodnoJson);
            return prethodnoStorage?.ToPodaciGrida();
        }

        public async Task<PodaciGrida?> PopRedoAsync(string istorijaId, PodaciGrida trenutnoStanje)
        {
            var db = GetDb();
            // Pop uklanja najnovije redo stanje; trenutno stanje se zatim čuva na undo steku.
            string? sledeceJson = await db.ListLeftPopAsync(RedoKey(istorijaId));
            if (string.IsNullOrEmpty(sledeceJson)) return null;

            // Održava se isti limit od 20 stanja na undo steku.
            var trenutnoStorage = RedisGridStorage.FromPodaciGrida(trenutnoStanje);
            string undoKey = UndoKey(istorijaId);
            await db.ListLeftPushAsync(undoKey, JsonSerializer.Serialize(trenutnoStorage));
            await db.ListTrimAsync(undoKey, 0, 19);

            var sledeceStorage = JsonSerializer.Deserialize<RedisGridStorage>(sledeceJson);
            return sledeceStorage?.ToPodaciGrida();
        }

        public async Task OcistiIstorijuAsync(string istorijaId)
        {
            var db = GetDb();
            // Istorija jednog uređivanja sastoji se od dva odvojena ključa, pa se brišu oba steka.
            await db.KeyDeleteAsync(UndoKey(istorijaId));
            await db.KeyDeleteAsync(RedoKey(istorijaId));
        }
    }
}