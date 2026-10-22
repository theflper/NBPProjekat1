using StackExchange.Redis;
using System.Text.Json;
using TerenSimulatorApi.Models;

namespace TerenSimulatorApi.Services
{
    public class RedisService
    {
        private readonly ConnectionMultiplexer _redis;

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

        public async Task<List<string>> UcitajNaziveNivoaAsync()
        {
            var db = GetDb();
            var nazivi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                        nazivi.Add(imeKljuča[5..]);
                    }
                }
            }

            return nazivi.OrderBy(naziv => naziv, StringComparer.OrdinalIgnoreCase).ToList();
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