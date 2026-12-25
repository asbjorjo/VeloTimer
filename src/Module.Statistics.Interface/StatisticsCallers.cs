namespace VeloTime.Module.Statistics.Interface;

/// <summary>How the Statistics API tells visitors from services inside the cluster, which also call it without a token.</summary>
public static class StatisticsCallers
{
    /// <summary>
    /// Marks a request made for someone outside the cluster. The API host's gateway route sets it on every request, and
    /// the WebUI and the public MCP endpoint set it on what they ask for signed-out visitors. Without a sign-in, a
    /// marked request gets no result with its exact time (api/statistics-public-contract.md "Signed-out callers").
    /// </summary>
    public const string OutsideHeader = "X-VeloTime-Outside";
}
