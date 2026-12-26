namespace VeloTime.Agent.Interface.Messages.Events;

/// <summary>
/// What an agent can do, sent on the agent topic on startup, whenever a capability changes, and when asked with
/// <see cref="Control.ReportCapabilitiesCommandV1"/>. The platform keeps only the latest report per agent, ordered by
/// <paramref name="ReportedAtUtc"/>. <paramref name="AgentType"/> is the constant the agent passes to
/// <c>PassingId.Create</c>, e.g. <c>P3</c>, <c>X2</c> or <c>Dummy</c>. <paramref name="ControlProtocolVersion"/> is
/// <see cref="AgentControl.ProtocolVersion"/>.
/// </summary>
public record AgentCapabilitiesV1(
    DateTime ReportedAtUtc,
    string AgentType,
    string AgentVersion,
    int ControlProtocolVersion,
    IReadOnlyList<AgentCapability> Capabilities);

/// <summary>
/// One capability. <paramref name="Name"/> is one of <see cref="AgentCapabilities"/> (unknown names are allowed).
/// <paramref name="PassingReplay"/> is set for <see cref="AgentCapabilities.PassingReplay"/>.
/// </summary>
public record AgentCapability(string Name, PassingReplayCapability? PassingReplay = null);

/// <summary>
/// The limits of one passing replay mode. <paramref name="Mode"/> is one of <see cref="PassingReplayModes"/>.
/// <paramref name="OldestAvailableUtc"/> is null when unknown; <paramref name="MaxRange"/> is the longest range one
/// request may cover, null when unlimited. <paramref name="Loops"/> says which loops the mode can replay right now, for
/// an agent whose loops do not all share one source (several decoders behind one agent). Null means the limits above
/// apply to every loop; agents that predate it send none.
/// </summary>
public record PassingReplayCapability(
    string Mode,
    DateTime? OldestAvailableUtc,
    TimeSpan? MaxRange,
    bool SupportsLoopFilter,
    IReadOnlyList<PassingReplayLoopCapability>? Loops = null);

/// <summary>
/// Whether one loop can be replayed right now. <paramref name="Available"/> is false while the source behind the loop is
/// away, for example a disconnected decoder; a request that covers the loop is then rejected as
/// <see cref="PassingReplayRejectionReasons.LoopUnavailable"/>. <paramref name="OldestAvailableUtc"/> is the oldest
/// passing time this loop can replay, null when it is that of the mode.
/// </summary>
public record PassingReplayLoopCapability(string LoopId, bool Available, DateTime? OldestAvailableUtc = null);

/// <summary>
/// Progress of a <see cref="Control.ReplayPassingsCommandV1"/>. <paramref name="State"/> is one of
/// <see cref="PassingReplayStates"/>; <paramref name="Reason"/> is set for <c>Rejected</c> (one of
/// <see cref="PassingReplayRejectionReasons"/>) and <c>Failed</c> (one of <see cref="PassingReplayFailureReasons"/>,
/// or free text for any other failure). <paramref name="NewInAgentStore"/> counts passings a <c>Source</c> replay added
/// to the agent store and is 0 for <c>AgentStore</c> replays. <paramref name="Rejected"/> counts records a
/// <c>Source</c> replay read but the agent could not turn into passings (for example a decoder record without a
/// passing number); they are not in <paramref name="Read"/> and were not published. <paramref name="RejectReasons"/>
/// groups them by reason, most frequent first, so the platform can show why; agents that predate it send none.
/// </summary>
public record PassingReplayStatusV1(
    Guid RequestId,
    DateTime ReportedAtUtc,
    string State,
    int Read,
    int Published,
    int NewInAgentStore,
    int Rejected,
    string? Reason,
    IReadOnlyList<PassingReplayRejectReasonV1>? RejectReasons = null);

/// <summary>
/// How many records of a <c>Source</c> replay the agent rejected for one <paramref name="Reason"/>. A status carries at
/// most <see cref="MaxReasons"/> of them, each reason at most <see cref="MaxReasonLength"/> characters; further distinct
/// reasons are counted under <see cref="OtherReason"/>.
/// </summary>
public record PassingReplayRejectReasonV1(string Reason, int Count)
{
    public const int MaxReasons = 20;
    public const int MaxReasonLength = 200;
    /// <summary>Collects the rejects whose reason did not fit in <see cref="MaxReasons"/>.</summary>
    public const string OtherReason = "Other reasons";
}

/// <summary>
/// A passing observed by an agent. <paramref name="SourcePassingId"/> is the agent's stable local passing ID and must
/// be a UUID; together with the AgentId message header it identifies the observation, so redelivery and replay are idempotent.
/// <paramref name="TransponderType"/> is one of <see cref="TransponderTypes"/>: the chip type, not the decoder.
/// </summary>
public record PassingObservedV1(Guid SourcePassingId, DateTime Time, string TransponderType, string TransponderId, string LoopId)
{
    public bool LowBattery { get; init; }
    public bool LowStrength { get; init; }
    public bool LowHits { get; init; }

    /// <summary>
    /// Signal strength of the read in the decoder's own units, as reported (no SI unit). Optional: null when the
    /// decoder or agent does not report it. Timing graphs it but applies no threshold; "low" is the decoder's
    /// <see cref="LowStrength"/> flag.
    /// </summary>
    public double? Strength { get; init; }

    /// <summary>
    /// Number of hits (reads) the decoder counted for the passing. Optional: null when not reported. Timing graphs
    /// it but applies no threshold; "low" is the decoder's <see cref="LowHits"/> flag.
    /// </summary>
    public int? Hits { get; init; }
}

/// <summary>
/// A periodic status sample for one timing loop. <paramref name="Time"/> is the decoder time in UTC; together with
/// the loop it identifies the sample, so redelivery and replay are idempotent. <paramref name="Noise"/> is the loop
/// noise in the decoder's own units, as reported (no SI unit). Every other field is optional: each agent sends what
/// its decoder offers, and Timing handles any of them being absent.
/// </summary>
public record LoopStatusV1(DateTime Time, string LoopId, double Noise)
{
    /// <summary>Loop triggers counted since the previous sample, if the decoder reports them.</summary>
    public int? LoopTriggers { get; init; }

    /// <summary>Decoder temperature in kelvin (SI).</summary>
    public double? DecoderTemperature { get; init; }

    /// <summary>Decoder input voltage in volt.</summary>
    public double? InputVoltage { get; init; }

    /// <summary>Whether the decoder clock is locked to GPS or another time source.</summary>
    public bool? TimeSynchronised { get; init; }

    /// <summary>GPS satellites in use, if the decoder has GPS.</summary>
    public int? SatellitesInUse { get; init; }

    /// <summary>The decoder's own ID or serial number, for tracing only.</summary>
    public string? DecoderId { get; init; }

    /// <summary>
    /// True when <see cref="Noise"/> and <see cref="PassingObservedV1.Strength"/> from this decoder share a scale, so
    /// Timing may show a signal-to-noise estimate. Null or false hides it.
    /// </summary>
    public bool? NoiseSharesStrengthScale { get; init; }
}

public record SystemConfigEvent(string SystemId, string Sport, string Description, bool IsActive);
public record LoopConfigEvent(string LoopId, string Name, int Order, string SystemId);
public record SegmentConfigEvent(string SegmentId, string Name, string StartLoopId, string EndLoopId, double Length, string SystemId);

public record InstallationLayoutEvent(List<SystemConfigEvent> Systems, List<LoopConfigEvent> TimingLoops, List<SegmentConfigEvent> Segments);
/// <summary>
/// One reading of an atmospheric sensor at the track (docs/atmospheric-conditions-plan.md, phase 4), sent about once a
/// minute per sensor. SI units: <paramref name="Time"/> in UTC, <see cref="Temperature"/> in kelvin,
/// <see cref="RelativeHumidity"/> as a fraction (0..1) and <see cref="Pressure"/> in pascal as measured (station
/// pressure, not reduced to sea level). <paramref name="SensorId"/> names the sensor within the agent and must stay the
/// same across restarts; <paramref name="Placement"/> is one of <see cref="AtmosphericSensorPlacements"/>. Each value is
/// optional, so a temperature-only probe sends just that. Together with the AgentId header the sensor and time
/// identify the reading, so redelivery is idempotent. Timing resolves the agent's facility and forwards the reading to
/// Conditions; values outside physical ranges are dropped.
/// </summary>
public record AtmosphericReadingV1(DateTime Time, string SensorId, string Placement)
{
    /// <summary>Air temperature in kelvin.</summary>
    public double? Temperature { get; init; }

    /// <summary>Relative humidity as a fraction, 0..1.</summary>
    public double? RelativeHumidity { get; init; }

    /// <summary>Air pressure where the sensor is, in pascal.</summary>
    public double? Pressure { get; init; }
}
