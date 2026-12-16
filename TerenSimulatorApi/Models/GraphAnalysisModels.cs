namespace TerenSimulatorApi.Models
{
    /// <summary>Island IDs stored in the selected graph.</summary>
    public sealed record GraphIslandListResponse(IReadOnlyList<int> IslandIds)
    {
        public int IslandCount => IslandIds.Count;
    }

    /// <summary>Simple cycles of the requested edge length in one saved level.</summary>
    public sealed record CycleSearchResponse(
        int RequestedLength,
        int MaxResults,
        IReadOnlyList<List<int>> Cycles);

    /// <summary>The shortest route between two islands, bounded by the level's island count.</summary>
    public sealed record ShortestPathResponse(
        int IslandCount,
        int MaxSteps,
        List<int>? Path,
        int? Steps)
    {
        public bool Found => Path is not null;
    }

    /// <summary>The largest connected component and islands outside it.</summary>
    public sealed record ConnectedComponentsResponse(
        List<int> LargestComponent,
        List<int> DisconnectedIslands,
        List<List<int>> OtherComponents
        );
    /// <summary>Island IDs with the highest bridge degree in one saved level.</summary>
    public sealed record MaximumDegreeResponse(
        int Degree,
        List<int> IslandIds);
}