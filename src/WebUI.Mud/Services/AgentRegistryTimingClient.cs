using VeloTime.Module.Timing.Client;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// The Timing client for agent registry calls. Issuing a password can take over a minute while Azure provisions the
/// login, so these calls go through their own HTTP client: no standard resilience handler (its 30 s total timeout would
/// cut them off, and its retries would repeat a POST that generates a password) and a longer client timeout.
/// </summary>
public sealed class AgentRegistryTimingClient(ITimingClient client)
{
    public const string HttpClientName = "timing-agent-registry";
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    public ITimingClient Client { get; } = client;
}
