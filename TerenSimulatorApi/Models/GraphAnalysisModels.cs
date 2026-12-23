namespace TerenSimulatorApi.Models
{
    public sealed record GraphIslandListResponse(IReadOnlyList<int> IslandIds)
    {
        public int IslandCount => IslandIds.Count;
    }
    public sealed record CycleSearchResponse(
        int RequestedLength,
        int MaxResults,
        IReadOnlyList<List<int>> Cycles);

    public sealed record ShortestPathResponse(
        int IslandCount,
        int MaxSteps,
        List<int>? Path,
        int? Steps)
    {
        public bool Found => Path is not null;
    }

    public sealed record ConnectedComponentsResponse(
        List<int> LargestComponent,
        List<int> DisconnectedIslands,
        List<List<int>> OtherComponents
        );
    public sealed record MaximumDegreeResponse(
        int Degree,
        List<int> IslandIds);
    public sealed record ReachabilityByLevelsResponse(
    int StartIslandId,
    int MaxSteps,
    List<List<int>> Levels);
}