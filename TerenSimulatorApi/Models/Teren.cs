using TerenSimulatorApi.Models;
namespace TerenSimulatorApi.Services
{
    public class Teren
    {
        private readonly int _sirina;
        private readonly int _visina;
        private readonly byte[] _gridBitMemorija;
        private readonly int[,] _idOstrvaPoCeliji;

        public List<Ostrvo> Ostrva { get; set; } = new();
        public int Sirina => _sirina;
        public int Visina => _visina;

        public byte[] DajSvuMemoriju() => _gridBitMemorija;

        public Teren(int sirina, int visina, byte[]? inicijalnaMemorija = null)
        {
            _sirina = sirina;
            _visina = visina;
            _idOstrvaPoCeliji = new int[sirina, visina];
            int ukupnoCelija = sirina * visina;
            int velicinaNiza = (ukupnoCelija + 3) / 4;

            if (inicijalnaMemorija != null && inicijalnaMemorija.Length == velicinaNiza)
            {
                _gridBitMemorija = (byte[])inicijalnaMemorija.Clone();
            }
            else
            {
                _gridBitMemorija = new byte[velicinaNiza];
            }
        }

        public void PostaviStanjeCelije(int x, int y, byte stanje)
        {
            if (x < 0 || x >= _sirina || y < 0 || y >= _visina) return;
            int indeksCelije = y * _sirina + x;
            int indeksBajta = indeksCelije / 4;
            int pozicijaBitova = (indeksCelije % 4) * 2;

            _gridBitMemorija[indeksBajta] &= (byte)~(0b11 << pozicijaBitova);
            _gridBitMemorija[indeksBajta] |= (byte)(stanje << pozicijaBitova);
        }

        public byte VratiStanjeCelije(int x, int y)
        {
            if (x < 0 || x >= _sirina || y < 0 || y >= _visina) return 3;
            int indeksCelije = y * _sirina + x;
            int indeksBajta = indeksCelije / 4;
            int pozicijaBitova = (indeksCelije % 4) * 2;
            return (byte)((_gridBitMemorija[indeksBajta] >> pozicijaBitova) & 0b11);
        }

        public void DetektujOstrva()
        {
            Ostrva.Clear();
            Array.Clear(_idOstrvaPoCeliji);
            bool[,] poseceno = new bool[_sirina, _visina];
            int idCounter = 1;

            for (int y = 0; y < _visina; y++)
            {
                for (int x = 0; x < _sirina; x++)
                {
                    if (VratiStanjeCelije(x, y) == 0 && !poseceno[x, y])
                    {
                        var novoOstrvo = new Ostrvo
                        {
                            Id = idCounter++,
                            MinX = x, MinY = y, MaxX = x, MaxY = y
                        };

                        var red = new Queue<(int X, int Y)>();
                        red.Enqueue((x, y));
                        poseceno[x, y] = true;

                        while (red.Count > 0)
                        {
                            var (tx, ty) = red.Dequeue();
                            _idOstrvaPoCeliji[tx, ty] = novoOstrvo.Id;
                            if (tx < novoOstrvo.MinX) novoOstrvo.MinX = tx;
                            if (tx > novoOstrvo.MaxX) novoOstrvo.MaxX = tx;
                            if (ty < novoOstrvo.MinY) novoOstrvo.MinY = ty;
                            if (ty > novoOstrvo.MaxY) novoOstrvo.MaxY = ty;

                            int[] dx = { 0, 0, -1, 1 };
                            int[] dy = { -1, 1, 0, 0 };

                            for (int i = 0; i < 4; i++)
                            {
                                int sx = tx + dx[i], sy = ty + dy[i];
                                if (sx >= 0 && sx < _sirina && sy >= 0 && sy < _visina)
                                {
                                    if (VratiStanjeCelije(sx, sy) == 0 && !poseceno[sx, sy])
                                    {
                                        poseceno[sx, sy] = true;
                                        red.Enqueue((sx, sy));
                                    }
                                }
                            }
                        }
                        Ostrva.Add(novoOstrvo);
                    }
                }
            }
        }

        public List<VezaMosta> PronadjiVezeMostova()
        {
            var veze = new List<VezaMosta>();
            if (Ostrva == null || Ostrva.Count < 2) return veze;

            int VratiIdOstrva(int x, int y)
            {
                return x >= 0 && x < Sirina && y >= 0 && y < Visina
                    ? _idOstrvaPoCeliji[x, y]
                    : -1;
            }

            foreach (var polaznoOstrvo in Ostrva)
            {
                var obodneCelije = new List<(int X, int Y)>();

                for (int y = polaznoOstrvo.MinY; y <= polaznoOstrvo.MaxY; y++)
                {
                    for (int x = polaznoOstrvo.MinX; x <= polaznoOstrvo.MaxX; x++)
                    {
                        if (_idOstrvaPoCeliji[x, y] == polaznoOstrvo.Id)
                        {
                            int[] dx = { 0, 0, -1, 1 };
                            int[] dy = { -1, 1, 0, 0 };
                            for (int i = 0; i < 4; i++)
                            {
                                int nx = x + dx[i], ny = y + dy[i];
                                if (VratiStanjeCelije(nx, ny) == 1)
                                {
                                    obodneCelije.Add((nx, ny));
                                }
                            }
                        }
                    }
                }

                foreach (var pocetakMosta in obodneCelije.Distinct())
                {
                    bool[,] posecenoMost = new bool[Sirina, Visina];
                    var red = new Queue<(int X, int Y)>();
                    red.Enqueue(pocetakMosta);
                    posecenoMost[pocetakMosta.X, pocetakMosta.Y] = true;

                    while (red.Count > 0)
                    {
                        var (tx, ty) = red.Dequeue();
                        int[] dx = { 0, 0, -1, 1 };
                        int[] dy = { -1, 1, 0, 0 };

                        for (int i = 0; i < 4; i++)
                        {
                            int sx = tx + dx[i], sy = ty + dy[i];
                            if (sx >= 0 && sx < Sirina && sy >= 0 && sy < Visina)
                            {
                                byte stanje = VratiStanjeCelije(sx, sy);
                                if (stanje == 1 && !posecenoMost[sx, sy])
                                {
                                    posecenoMost[sx, sy] = true;
                                    red.Enqueue((sx, sy));
                                }
                                else if (stanje == 0)
                                {
                                    int ciljniId = VratiIdOstrva(sx, sy);
                                    if (ciljniId > 0 && ciljniId != polaznoOstrvo.Id)
                                    {
                                        veze.Add(new VezaMosta
                                        {
                                            Ostrvo1Id = Math.Min(polaznoOstrvo.Id, ciljniId),
                                            Ostrvo2Id = Math.Max(polaznoOstrvo.Id, ciljniId)
                                        });
                                    }
                                }
                            }
                        }
                    }
                }
            }
            return veze.DistinctBy(v => new { v.Ostrvo1Id, v.Ostrvo2Id }).ToList();
        }
    }
}