using TerenSimulatorApi.Models;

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
    }
}