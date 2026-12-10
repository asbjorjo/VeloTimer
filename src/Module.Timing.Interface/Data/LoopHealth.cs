namespace VeloTime.Module.Timing.Interface.Data;

/// <summary>
/// Current state of every loop, grouped by installation (Timing admin only). Times are UTC. Noise and strength are in
/// the decoder's own units. "Low" counts are the decoder's own flags; Timing applies no thresholds.
/// </summary>
public sealed record LoopHealthOverview(DateTimeOffset ObservedAt, int PassingWindowSeconds, IReadOnlyList<LoopHealthInstallation> Installations);

public sealed record LoopHealthInstallation(Guid InstallationId, string AgentId, string Description, DateTimeOffset? LastSeen,
    IReadOnlyList<LoopHealthCurrent> Loops, Guid FacilityId, string AgentStatus, string? AgentVersion,
    DateTimeOffset? AgentTokenFetchedAt, DateTimeOffset? EnrollmentCodeExpiresAt, string Health);

/// <summary>
/// The derived agent state on the loop health overview (docs/facility-admin-overview-plan.md "Agents and loops"):
/// <see cref="Online"/> when a passing or loop status arrived within the online window, <see cref="Idle"/> when only a
/// token fetch within the last hour shows the agent running, <see cref="Offline"/> otherwise; <see cref="Pending"/> and
/// <see cref="Revoked"/> follow the installation's agent status.
/// </summary>
public static class AgentHealth
{
    public const string Online = "Online";
    public const string Idle = "Idle";
    public const string Offline = "Offline";
    public const string Pending = "Pending";
    public const string Revoked = "Revoked";
}

/// <param name="LastStatusAt">Decoder time of the latest status sample; null when the loop never sent one.</param>
/// <param name="LatestNoise">Noise of the latest status sample.</param>
/// <param name="TimeSynchronised">Time-sync state of the latest status sample; null when not reported.</param>
/// <param name="Passings">Passings in the overview's passing window (last hour).</param>
/// <param name="NoiseTrend">Mean noise per 5-minute bucket over the last hour, oldest first; null for buckets without samples.</param>
public sealed record LoopHealthCurrent(Guid TimingPointId, string LoopId, string Description, DateTimeOffset? LastStatusAt,
    double? LatestNoise, bool? TimeSynchronised, int Passings, int LowStrengthPassings, int LowHitsPassings, int LowBatteryPassings,
    IReadOnlyList<double?> NoiseTrend);

/// <summary>
/// Loop health series for one installation. Only buckets with status samples or passings are listed. Temperature is in
/// kelvin and voltage in volt.
/// </summary>
public sealed record LoopHealthSeries(Guid InstallationId, DateTimeOffset From, DateTimeOffset To, int BucketSeconds,
    IReadOnlyList<LoopHealthLoopSeries> Loops);

public sealed record LoopHealthLoopSeries(Guid TimingPointId, string LoopId, string Description, IReadOnlyList<LoopHealthBucket> Buckets);

/// <param name="SignalToNoise">Mean strength divided by mean noise, only when every status sample in the bucket came from an
/// agent that declared noise and strength share a scale; otherwise null.</param>
/// <param name="P10Strength">10th percentile of passing strength: the weak tail of reads.</param>
public sealed record LoopHealthBucket(
    DateTimeOffset Start,
    int StatusSamples,
    double? NoiseMin,
    double? NoiseMean,
    double? NoiseMax,
    double? TemperatureMin,
    double? TemperatureMean,
    double? TemperatureMax,
    double? VoltageMin,
    double? VoltageMean,
    double? VoltageMax,
    long? LoopTriggers,
    int SyncSamples,
    int UnsynchronisedSamples,
    int Passings,
    int LowStrengthPassings,
    int LowHitsPassings,
    int LowBatteryPassings,
    int Transponders,
    int LowStrengthTransponders,
    int LowHitsTransponders,
    double? MeanStrength,
    double? P10Strength,
    double? MeanHits,
    double? SignalToNoise);

/// <summary>
/// A transponder the decoders flagged with low strength or low hits at an installation in a range.
/// <paramref name="LowRatio"/> is the share of its passings with either flag.
/// </summary>
public sealed record LoopHealthTransponder(Guid TransponderId, string TransponderType, string SystemId, string DisplayCode, string Label,
    int Passings, int LowStrengthPassings, int LowHitsPassings, int LowBatteryPassings, double LowRatio, int Loops, int WeakLoops);
