namespace VeloTime.Agent.Capabilities;

/// <summary>Agent identity and capability reporting settings, bound from the <c>Agent</c> configuration section.</summary>
public sealed class AgentOptions
{
    public const string Section = "Agent";

    /// <summary>
    /// The agent ID: from enrollment when <see cref="ApiUrl"/> is set, else from <c>VELOTIME_AGENT</c>. Set by <c>ConfigureAgent</c>.
    /// </summary>
    public string AgentId { get; set; } = string.Empty;

    /// <summary>
    /// The constant the agent passes to <see cref="Identity.PassingId.Create(string, ReadOnlySpan{byte})"/>, e.g.
    /// <c>P3</c>, <c>X2</c> or <c>Dummy</c>. Pass it to <c>ConfigureAgent</c> or set <c>Agent:AgentType</c>.
    /// </summary>
    public string AgentType { get; set; } = "Unknown";

    /// <summary>
    /// The VeloTime API root, e.g. <c>https://api.veloti.me/</c> (environment <c>VELOTIME_Agent__ApiUrl</c>). When set the
    /// agent enrolls with <see cref="EnrollmentCode"/> and connects with short-lived tokens from the Timing API; when not,
    /// it uses <c>ConnectionStrings:MessageBus</c> and <c>VELOTIME_AGENT</c> (static mode, for local development and tests).
    /// </summary>
    public string? ApiUrl { get; set; }

    /// <summary>
    /// The one-time code from Admin → Timing installations → Agent access (<c>VELOTIME_Agent__EnrollmentCode</c>). Needed
    /// for the first start; later starts reuse the stored identity. A different code makes the agent enroll again.
    /// </summary>
    public string? EnrollmentCode { get; set; }

    /// <summary>Reported agent version; defaults to the entry assembly's informational version.</summary>
    public string? AgentVersion { get; set; }

    /// <summary>Send <c>AgentCapabilitiesV1</c> on startup, on change and on request. On by default.</summary>
    public bool ReportCapabilities { get; set; } = true;

    /// <summary>How long to wait before retrying a report that could not be enqueued.</summary>
    public TimeSpan ReportRetryDelay { get; set; } = TimeSpan.FromSeconds(30);
}
