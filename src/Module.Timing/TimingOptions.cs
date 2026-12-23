namespace VeloTime.Module.Timing;

/// <summary>Timing module settings, bound from the <c>Timing</c> configuration section.</summary>
public class TimingOptions
{
    public const string SectionName = "Timing";

    /// <summary>
    /// The smallest step by which <c>Installation.LastSeen</c> advances. Passings and loop status arrive every few
    /// seconds; writing every one would rewrite the installation row and churn its cache entry. Default 30 s.
    /// </summary>
    public TimeSpan LastSeenResolution { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// An agent counts as online on the loop health overview while its last passing, loop status or atmospheric reading is
    /// at most this old.
    /// Default 5 min.
    /// </summary>
    public TimeSpan AgentOnlineWindow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// An agent that is not online counts as idle (running, decoder quiet) while it fetched a Service Bus token within this
    /// window. Tokens last an hour, so a running agent fetches at least hourly. Default 1 h.
    /// </summary>
    public TimeSpan AgentIdleWindow { get; set; } = TimeSpan.FromHours(1);
}
