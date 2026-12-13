namespace VeloTime.Module.Facilities.Interface.Messages;

/// <summary>
/// Version 1 of the facility sport change event (docs/multi-sport-plan.md): one event per sport edit, enqueued through
/// the Facilities outbox in the edit's transaction. [AffectedFromUtc, AffectedToUtc) is the interval whose sport or
/// sport settings may have changed; null bounds are unbounded. Consumers read the facility's course history
/// (which carries the sport assignments) again and recompute results in that interval.
/// </summary>
public sealed record FacilitySportChangedV1(
    Guid EventId,
    Guid ChangeId,
    DateTimeOffset OccurredAtUtc,
    Guid FacilityId,
    DateTimeOffset? AffectedFromUtc,
    DateTimeOffset? AffectedToUtc);
