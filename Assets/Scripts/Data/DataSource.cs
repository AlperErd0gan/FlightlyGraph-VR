/// <summary>
/// Where the loaded graph's data comes from, and the credit line the panels show for it
/// (DataDashboard footer, StartPanel). EUROCONTROL data is research-licensed: keep the wording
/// in line with the licence.
/// </summary>
public static class DataSource
{
    /// <summary>True when the graph uses the EUROCONTROL files (*_ectrl).</summary>
    public static bool IsEurocontrol(GraphLoader graph) =>
        graph != null && ((graph.nodesFileName ?? "").Contains("ectrl") || (graph.edgesFileName ?? "").Contains("ectrl"));

    /// <summary>One line naming the data source of the loaded graph.</summary>
    public static string Credit(GraphLoader graph) =>
        IsEurocontrol(graph)
            ? "Flight data: EUROCONTROL (used under a research licence)"
            : "Airport and route data: OpenFlights";
}
