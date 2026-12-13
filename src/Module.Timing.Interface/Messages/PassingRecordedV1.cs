namespace VeloTime.Module.Timing.Interface.Messages;

/// <summary>
/// A passing fact that Timing has durably recorded. Published through the Timing outbox in the same transaction
/// as the passing row, exactly once per <paramref name="PassingId"/>. Consumers must treat redelivery as a no-op.
/// A passing that came from an agent replay carries the <see cref="ReplayHeader"/> application property (the
/// replay request ID), which routes it to the <c>statistics-replay</c> subscription instead of <c>statistics</c>.
/// </summary>
public record PassingRecordedV1(
    Guid PassingId,
    Guid InstallationId,
    Guid TimingPointId,
    Guid TransponderId,
    DateTime Time,
    bool LowBattery,
    bool LowStrength,
    bool LowHits)
{
    /// <summary>Application property naming the replay a passing came from; absent on live passings.</summary>
    public const string ReplayHeader = "Replay";
}
