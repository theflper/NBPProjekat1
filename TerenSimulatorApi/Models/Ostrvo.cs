namespace TerenSimulatorApi.Models
{
    public class Ostrvo
    {
        public int Id { get; set; }
        public int MinX { get; set; }
        public int MinY { get; set; }
        public int MaxX { get; set; }
        public int MaxY { get; set; }
    }

    public class VezaMosta
    {
        public int Ostrvo1Id { get; set; }
        public int Ostrvo2Id { get; set; }
    }
    // DTO klasa za prihvatanje podataka sa frontenda (gde JS šalje brojeve)
    public class GridRequestDto
    {
        [System.ComponentModel.DataAnnotations.Range(7, 25)]
        public int Sirina { get; set; }
        [System.ComponentModel.DataAnnotations.Range(7, 25)]
        public int Visina { get; set; }
        public int[] GridBitMemorija { get; set; } = Array.Empty<int>(); // Niz svih ćelija sa frontenda (npr. 625 komada)
        public int[]? PrethodnoGridBitMemorija { get; set; }
        public string IstorijaId { get; set; } = "default";

        // PRAVO BIT-PAKOVANJE: Svake 4 ćelije (po 2 bita) se pakuju u 1 bajt!
        public byte[] ToByteArray()
        {
            int ukupnoCelija = Sirina * Visina;
            int velicinaNizaBajtova = (ukupnoCelija + 3) / 4; // Za 625 ćelija ovo je tačno 157 bajtova!
            byte[] bajtovi = new byte[velicinaNizaBajtova];

            for (int i = 0; i < GridBitMemorija.Length && i < ukupnoCelija; i++)
            {
                int indeksBajta = i / 4;
                int pozicijaBitova = (i % 4) * 2;
                byte stanje = (byte)(GridBitMemorija[i] & 0b11); // Uzimamo samo 2 bita (0, 1, 2)

                bajtovi[indeksBajta] |= (byte)(stanje << pozicijaBitova);
            }
            return bajtovi;
        }
    }

    public class DeoTerenaDto
    {
        public string Naziv { get; set; } = string.Empty;
        public int Sirina { get; set; }
        public int Visina { get; set; }
        public int[] GridBitMemorija { get; set; } = Array.Empty<int>();
    }

    public class PodaciGrida
    {
        public int Sirina { get; set; } = 8;
        public int Visina { get; set; } = 8;
        
        // KLJUČNO: Mora biti int[] ka frontendu da bi JS i Canvas radili bez Base64 grešaka!
        public int[] GridBitMemorija { get; set; } = Array.Empty<int>();
        
        public List<Ostrvo> Ostrva { get; set; } = new();
        public List<VezaMosta> Veze { get; set; } = new();

        // Pomoćna metoda koja pakuje int[] u byte[] (za Redis / bit-pakovanje)
        public byte[] ToByteArray()
        {
            int ukupnoCelija = Sirina * Visina;
            int velicinaNizaBajtova = (ukupnoCelija + 3) / 4;
            byte[] bajtovi = new byte[velicinaNizaBajtova];

            for (int i = 0; i < GridBitMemorija.Length && i < ukupnoCelija; i++)
            {
                int indeksBajta = i / 4;
                int pozicijaBitova = (i % 4) * 2;
                byte stanje = (byte)(GridBitMemorija[i] & 0b11);
                bajtovi[indeksBajta] |= (byte)(stanje << pozicijaBitova);
            }
            return bajtovi;
        }

        // Pomoćna metoda za punjenje iz byte[] niza
        public static int[] FromByteArray(byte[]? bajtovi, int sirina, int visina)
        {
            if (bajtovi == null) return Array.Empty<int>();
            int ukupnoCelija = sirina * visina;
            int[] niz = new int[ukupnoCelija];

            for (int i = 0; i < ukupnoCelija; i++)
            {
                int indeksBajta = i / 4;
                int pozicijaBitova = (i % 4) * 2;
                if (indeksBajta < bajtovi.Length)
                {
                    niz[i] = (bajtovi[indeksBajta] >> pozicijaBitova) & 0b11;
                }
            }
            return niz;
        }

        public PodaciGrida() { }

        public PodaciGrida(int sirina, int visina)
        {
            Sirina = sirina;
            Visina = visina;
            GridBitMemorija = new int[sirina * visina];
        }
    }

    /// <summary>Describes a saved level backup.</summary>
    public sealed record NivoBackupResponse(string Id, string Naziv, DateTimeOffset Sacuvan);

    /// <summary>Contains the saved grid data for a level backup.</summary>
    public sealed record NivoBackupDetaljiResponse(
        string Id,
        string Naziv,
        DateTimeOffset Sacuvan,
        PodaciGrida Podaci);

    /// <summary>Provides the name to use when saving a backup as a level copy.</summary>
    public sealed record SacuvajKopijuBackupaRequest(string Naziv);
}