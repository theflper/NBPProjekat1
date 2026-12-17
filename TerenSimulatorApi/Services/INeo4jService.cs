using TerenSimulatorApi.Models;
/*
Dodati su indeksi u bazi Neo4J radi optimizacije upita sa:
CREATE INDEX ostrvo_nivo_idx IF NOT EXISTS FOR (o:Ostrvo) ON (o.nivo);
CREATE INDEX ostrvo_nivo_id_idx IF NOT EXISTS FOR (o:Ostrvo) ON (o.nivo, o.id);
oni ubrzavaju kod jer je pretraga uvek po nivou a često i po id-ju ostrva.
*/
namespace TerenSimulatorApi.Services
{
    public interface INeo4jService
    {
        /// <summary>
        /// U Neo4j-u zamenjuje graf nivoa: prvo uklanja stara ostrva i veze, zatim upisuje prosleđeni graf.
        /// </summary>
        Task SnimiGrafZaNivoAsync(string nazivNivoa, List<Ostrvo> ostrva, List<VezaMosta> veze);

        /// <summary>Uklanja ostrva i njihove veze za dati nivo iz Neo4j baze.</summary>
        Task ObrisiGrafZaNivoAsync(string nazivNivoa);

        /// <summary>Vraća sortirane ID-jeve ostrva upisane u Neo4j za nivo.</summary>
        Task<GraphIslandListResponse> UcitajIdOstrvaAsync(string nazivNivoa, CancellationToken cancellationToken);

        /// <summary>Traži Hamiltonov put u grafu nivoa; vraća praznu listu ako put ne postoji.</summary>
        Task<List<int>> PronadjiHamiltonovPutAsync(string nazivNivoa);

        /// <summary>Traži cikluse zadate dužine i ograničava broj vraćenih rezultata parametrom limit.</summary>
        Task<CycleSearchResponse> PronadjiCikluseAsync(string nazivNivoa, int duzina, int limit, CancellationToken cancellationToken);

        /// <summary>Traži najkraći put između dva ostrva, uz opcioni maksimum broja mostova.</summary>
        Task<ShortestPathResponse> PronadjiNajkraciPutAsync(string nazivNivoa, int pocetakId, int krajId, int? trazeniMaksimum, CancellationToken cancellationToken);

        /// <summary>Vraća najveću povezanu komponentu i ID-jeve ostrva izvan nje.</summary>
        Task<ConnectedComponentsResponse> PronadjiPovezaneKomponenteAsync(string nazivNivoa, CancellationToken cancellationToken);

        /// <summary>Vraća najveći stepen čvora u grafu i ID-jeve ostrva koja ga imaju.</summary>
        Task<MaximumDegreeResponse> PronadjiNajveciStepenAsync(string nazivNivoa, CancellationToken cancellationToken);
    }
}