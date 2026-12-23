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
        Task SnimiGrafZaNivoAsync(string nazivNivoa, List<Ostrvo> ostrva, List<VezaMosta> veze);
        Task ObrisiGrafZaNivoAsync(string nazivNivoa);
        Task<GraphIslandListResponse> UcitajIdOstrvaAsync(string nazivNivoa, CancellationToken cancellationToken);
        Task<List<int>> PronadjiHamiltonovPutAsync(string nazivNivoa);
        Task<CycleSearchResponse> PronadjiCikluseAsync(string nazivNivoa, int duzina, int limit, CancellationToken cancellationToken);
        Task<ShortestPathResponse> PronadjiNajkraciPutAsync(string nazivNivoa, int pocetakId, int krajId, int? trazeniMaksimum, CancellationToken cancellationToken);
        Task<ConnectedComponentsResponse> PronadjiPovezaneKomponenteAsync(string nazivNivoa, CancellationToken cancellationToken);
        Task<MaximumDegreeResponse> PronadjiNajveciStepenAsync(string nazivNivoa, CancellationToken cancellationToken);
        Task<ReachabilityByLevelsResponse> PronadjiDostiznostPoNivoimaAsync(string nazivNivoa, int pocetakId, int maksimalnoKoraka, CancellationToken cancellationToken);
    }
}