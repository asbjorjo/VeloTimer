using VeloTime.Module.Timing.Client;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// The Timing client for dead-letter calls, without the standard resilience handler. A repeated resubmit or delete finds
/// its messages gone and reports them as not done, and repeated reads add load just when Service Bus is throttling.
/// The Timing API answers within about 10 seconds.
/// </summary>
public sealed class DeadLetterTimingClient(ITimingClient client)
{
    public const string HttpClientName = "timing-dead-letters";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public ITimingClient Client { get; } = client;
}
