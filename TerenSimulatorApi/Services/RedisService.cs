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
        private const string PartIndexKey = "delovi:index";
        private const string RecentPartsKey = "delovi:skorasnji";
        private readonly SemaphoreSlim _levelIndexLock = new(1, 1);
        private bool _levelIndexInitialized;

        public RedisService(IConfiguration config)
        {
            string connStr = config.GetConnectionString("Redis") ?? "localhost:6379";
            _redis = ConnectionMultiplexer.Connect(connStr);
        }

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

        public async Task SnimiNivoAsync(string naziv, PodaciGrida data)
        {
            var db = GetDb();
            var storageModel = RedisGridStorage.FromPodaciGrida(data);
            string json = JsonSerializer.Serialize(storageModel);
            await db.StringSetAsync($"nivo:{naziv}", json);
            await db.SortedSetAddAsync(LevelIndexKey, naziv, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public async Task<PodaciGrida?> UcitajNivoAsync(string naziv)
        {
            var db = GetDb();
            string? json = await db.StringGetAsync($"nivo:{naziv}");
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
            await EnsureLevelIndexAsync(db);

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

        private async Task EnsureLevelIndexAsync(IDatabase db)
        {
            if (_levelIndexInitialized) return;
            await _levelIndexLock.WaitAsync();
            try
            {
                if (_levelIndexInitialized) return;
                var legacyEntries = new List<SortedSetEntry>();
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
            string normalizedName = deo.Naziv.Trim().ToUpperInvariant();
            RedisKey deoKey = PartKey(normalizedName);
            var db = GetDb();
            await db.HashSetAsync(deoKey, new HashEntry[]
            {
                new("naziv", deo.Naziv.Trim()),
                new("podaci", packed)
            });
            await db.SortedSetAddAsync(PartIndexKey, normalizedName, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public async Task<List<DeoTerenaDto>> PretraziDeloveAsync(string pretraga = "")
        {
            string trimmedSearch = pretraga.Trim();
            if (string.IsNullOrWhiteSpace(trimmedSearch)) return new List<DeoTerenaDto>();

            var db = GetDb();
            var matchingEntries = new List<SortedSetEntry>();
            await foreach (SortedSetEntry entry in db.SortedSetScanAsync(PartIndexKey, pageSize: 500))
            {
                if (entry.Element.ToString().Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase))
                {
                    matchingEntries.Add(entry);
                }
            }

            var tasks = matchingEntries
                .OrderByDescending(entry => entry.Score)
                .Select(entry => UcitajDeoAsync(entry.Element.ToString()));
            var results = await Task.WhenAll(tasks);
            return results.Where(deo => deo != null).Select(deo => deo!).ToList();
        }

        public async Task<List<DeoTerenaDto>> UcitajSkorasnjeDeloveAsync()
        {
            var db = GetDb();
            RedisValue[] names = await db.SortedSetRangeByRankAsync(
                RecentPartsKey, 0, 4, Order.Descending);
            var tasks = names.Select(name => UcitajDeoAsync(name.ToString()));
            var results = await Task.WhenAll(tasks);
            return results.Where(deo => deo != null).Select(deo => deo!).ToList();
        }

        public async Task<bool> ZabeleziKoriscenjeDelaAsync(string naziv)
        {
            string normalizedName = naziv.Trim().ToUpperInvariant();
            var db = GetDb();
            if (!await db.KeyExistsAsync(PartKey(normalizedName))) return false;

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

        private static string UndoKey(string istorijaId) => $"istorija:{istorijaId}:undo";
        private static string RedoKey(string istorijaId) => $"istorija:{istorijaId}:redo";

        public async Task SacuvajUndoAsync(string istorijaId, PodaciGrida data)
        {
            var db = GetDb();
            var storageModel = RedisGridStorage.FromPodaciGrida(data);
            string json = JsonSerializer.Serialize(storageModel);

            string undoKey = UndoKey(istorijaId);
            await db.ListLeftPushAsync(undoKey, json);
            await db.ListTrimAsync(undoKey, 0, 19);
            await db.KeyDeleteAsync(RedoKey(istorijaId));
        }

        public async Task<PodaciGrida?> PopUndoAsync(string istorijaId, PodaciGrida trenutnoStanje)
        {
            var db = GetDb();
            string? prethodnoJson = await db.ListLeftPopAsync(UndoKey(istorijaId));
            if (string.IsNullOrEmpty(prethodnoJson)) return null;

            // Trenutno stanje prebacujemo na Redo stek (pakujemo u byte[])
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
            string? sledeceJson = await db.ListLeftPopAsync(RedoKey(istorijaId));
            if (string.IsNullOrEmpty(sledeceJson)) return null;

            // Vraćamo trenutno stanje nazad na Undo stek (pakujemo u byte[])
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
            await db.KeyDeleteAsync(UndoKey(istorijaId));
            await db.KeyDeleteAsync(RedoKey(istorijaId));
        }
    }
}