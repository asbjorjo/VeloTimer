namespace VeloTime.Agent.Interface;

/// <summary>
/// Capability names an agent can list in <see cref="Messages.Events.AgentCapabilitiesV1"/>. Timing keeps and shows
/// names it does not know but never acts on them, so a new capability needs no Timing release to become visible.
/// </summary>
public static class AgentCapabilities
{
    /// <summary>
    /// The agent can send passings for a time range again. One entry per supported mode, each carrying its limits in
    /// <see cref="Messages.Events.AgentCapability.PassingReplay"/>.
    /// </summary>
    public const string PassingReplay = "passing-replay";

    /// <summary>The agent handles <see cref="Messages.Control.PauseAgentCommand"/> and <see cref="Messages.Control.ResumeAgentCommand"/>.</summary>
    public const string PauseResume = "control.pause-resume";

    /// <summary>The agent sends <see cref="Messages.Events.AtmosphericReadingV1"/> from at least one sensor at the track.</summary>
    public const string AtmosphericSensor = "atmospheric-sensor";
}

/// <summary>Values of <see cref="Messages.Events.PassingReplayCapability.Mode"/> and <see cref="Messages.Control.ReplayPassingsCommandV1.Mode"/>.</summary>
public static class PassingReplayModes
{
    /// <summary>Re-publish passings from the agent's own store (<c>agent.passing</c>).</summary>
    public const string AgentStore = "AgentStore";

    /// <summary>Read passings again from the decoder or timing server behind the agent.</summary>
    public const string Source = "Source";
}

/// <summary>Values of <see cref="Messages.Events.PassingReplayStatusV1.State"/>.</summary>
public static class PassingReplayStates
{
    public const string Accepted = "Accepted";
    public const string Rejected = "Rejected";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
}

/// <summary>Values of <see cref="Messages.Events.PassingReplayStatusV1.Reason"/> when the agent rejects a request.</summary>
public static class PassingReplayRejectionReasons
{
    public const string UnsupportedMode = "UnsupportedMode";
    public const string RangeTooLong = "RangeTooLong";
    public const string OutOfRetention = "OutOfRetention";
    public const string SourceUnavailable = "SourceUnavailable";
    public const string Expired = "Expired";
    public const string Busy = "Busy";
    /// <summary><c>FromUtc</c> is not before <c>ToUtc</c>.</summary>
    public const string InvalidRange = "InvalidRange";
    /// <summary>Loop IDs were given but the mode does not support a loop filter.</summary>
    public const string LoopFilterUnsupported = "LoopFilterUnsupported";
    /// <summary>
    /// The request covers a loop whose source is away (<see cref="Messages.Events.PassingReplayLoopCapability"/>), either
    /// named in <c>LoopIds</c> or because no loops were named. Ask again for only the loops that are available.
    /// </summary>
    public const string LoopUnavailable = "LoopUnavailable";
    /// <summary>
    /// The request covers several loops and starts before the oldest passing one of them can replay
    /// (<see cref="Messages.Events.PassingReplayLoopCapability.OldestAvailableUtc"/>). Start later, or replay the loops separately.
    /// </summary>
    public const string LoopsNotCovered = "LoopsNotCovered";
    /// <summary>
    /// The agent is paused (<see cref="Messages.Control.PauseAgentCommand"/>), so it sends no replayed passings. Also
    /// set on a <c>Running</c> status while a replay that was already running holds for the pause.
    /// </summary>
    public const string Paused = "Paused";
}

/// <summary>
/// Values of <see cref="Messages.Events.PassingReplayStatusV1.Reason"/> for a <c>Failed</c> replay with a known cause.
/// Any other failure carries a free-text reason. Passings read before the failure were published.
/// </summary>
public static class PassingReplayFailureReasons
{
    /// <summary>The timing source went away while the replay read it (decoder or server disconnected). Retry later.</summary>
    public const string SourceUnavailable = "SourceUnavailable";
    /// <summary>The replay ran longer than the agent's maximum replay duration and was stopped.</summary>
    public const string Timeout = "Timeout";
}

/// <summary>Topic, header and protocol constants shared by agents and the platform for the agent control plane.</summary>
public static class AgentControl
{
    /// <summary>The control protocol version described by this contract set.</summary>
    public const int ProtocolVersion = 2;

    /// <summary>
    /// Topic for commands sent to agents. Each agent provisions its own subscription, named after its agent ID, with a
    /// correlation filter on the <see cref="AgentIdHeader"/> application property.
    /// </summary>
    public const string Topic = "velotime-agent-control";

    /// <summary>Application property naming the agent: set by agents on everything they send, and by the platform on every command.</summary>
    public const string AgentIdHeader = "AgentId";

    /// <summary>
    /// Application property on a replayed <see cref="Messages.Events.PassingObservedV1"/> naming the
    /// <see cref="Messages.Control.ReplayPassingsCommandV1.RequestId"/>. A header, not payload, so payload equality and
    /// Timing's deduplication are unaffected.
    /// </summary>
    public const string ReplayRequestIdHeader = "ReplayRequestId";
}

/// <summary>Values of <see cref="Messages.Events.AtmosphericReadingV1.Placement"/>: where the sensor measures.</summary>
public static class AtmosphericSensorPlacements
{
    /// <summary>Inside the hall, where riders are.</summary>
    public const string Indoor = "Indoor";

    /// <summary>Outdoors, next to an outdoor track or outside a hall.</summary>
    public const string Outdoor = "Outdoor";

    public static bool IsKnown(string? placement) => placement is Indoor or Outdoor;
}
