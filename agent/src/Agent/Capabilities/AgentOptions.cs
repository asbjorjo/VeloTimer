namespace VeloTime.Agent.Capabilities;

/// <summary>Agent identity and capability reporting settings, bound from the <c>Agent</c> configuration section.</summary>
public sealed class AgentOptions
{
    public const string Section = "Agent";

    /// <summary>
    /// The agent ID (<c>VELOTIME_Agent__AgentId</c>; <c>VELOTIME_AGENT</c> is an alias), the installation's ID in Admin.
    /// Required: an enrolled agent checks that its enrollment code belongs to it. One of the two local settings
    /// (docs/agent-remote-configuration-plan.md, section 1).
    /// </summary>
    public string AgentId { get; set; } = string.Empty;

    /// <summary>
    /// The constant the agent passes to <see cref="Identity.PassingId.Create(string, ReadOnlySpan{byte})"/>, e.g.
    /// <c>P3</c>, <c>X2</c> or <c>Dummy</c>. Pass it to <c>ConfigureAgent</c> or set <c>Agent:AgentType</c>.
    /// </summary>
    public string AgentType { get; set; } = "Unknown";

    /// <summary>
    /// Overrides the VeloTime API root that the enrollment code carries, e.g. <c>https://api.veloti.me/</c>
    /// (<c>VELOTIME_Agent__ApiUrl</c>). For development only; codes from an API without an enrollment address need it.
    /// Without enrollment settings and with <c>ConnectionStrings:MessageBus</c> the agent runs in static mode (tests).
    /// </summary>
    public string? ApiUrl { get; set; }

    /// <summary>
    /// The one-time code from Admin → Timing installations → Agent access (<c>VELOTIME_Agent__EnrollmentCode</c>), which
    /// also carries the API address. Needed for the first start; later starts reuse the stored identity and address. A
    /// different code makes the agent enroll again.
    /// </summary>
    public string? EnrollmentCode { get; set; }

    /// <summary>Reported agent version; defaults to the entry assembly's informational version.</summary>
    public string? AgentVersion { get; set; }

    /// <summary>Send <c>AgentCapabilitiesV1</c> on startup, on change and on request. On by default.</summary>
    public bool ReportCapabilities { get; set; } = true;

    /// <summary>How long to wait before retrying a report that could not be enqueued.</summary>
    public TimeSpan ReportRetryDelay { get; set; } = TimeSpan.FromSeconds(30);
}
