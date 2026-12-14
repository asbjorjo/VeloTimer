namespace VeloTime.Module.Statistics.Interface.Messages;

/// <summary>
/// Version 1 of the riding session change event (docs/session-export-plan.md, phase 3), enqueued through the Statistics
/// outbox in the recompute transaction that changed the session. Published for a session with an owner when it is
/// created, and when it changes after it closed (<see cref="ClosesAtUtc"/> had passed) or got a new owner. A session
/// growing while it is open sends nothing more: consumers that wait for it to close read it again at
/// <see cref="ClosesAtUtc"/>, which only moves later while it grows. Consumers re-read the session rather than trust
/// this snapshot, and must accept repeats and any order.
/// </summary>
/// <param name="EventId">Unique per event; the Service Bus message id.</param>
/// <param name="SessionId">The riding session.</param>
/// <param name="RiderId">The session's owner (the stats profile user id) after the change.</param>
/// <param name="FacilityId">Where it was ridden.</param>
/// <param name="TimeStartUtc">First passing of the session.</param>
/// <param name="TimeEndUtc">Last passing of the session.</param>
/// <param name="ClosesAtUtc">When the session closes if no passing follows: <paramref name="TimeEndUtc"/> plus the sport's session gap.</param>
/// <param name="Change">Why it was sent.</param>
/// <param name="OccurredAtUtc">When the recompute ran.</param>
public sealed record RidingSessionChangedV1(
    Guid EventId,
    Guid SessionId,
    Guid RiderId,
    Guid FacilityId,
    DateTimeOffset TimeStartUtc,
    DateTimeOffset TimeEndUtc,
    DateTimeOffset ClosesAtUtc,
    RidingSessionChange Change,
    DateTimeOffset OccurredAtUtc);

/// <summary>Why a <see cref="RidingSessionChangedV1"/> was sent.</summary>
public enum RidingSessionChange
{
    /// <summary>A new session.</summary>
    Created,
    /// <summary>A closed session changed (a late passing, a configuration or ownership recompute).</summary>
    Updated,
    /// <summary>The session got a new owner.</summary>
    OwnerChanged,
    /// <summary>The session is gone (merged into another by a late passing, or no passings left); <c>RiderId</c> is the
    /// owner it had. Reading it returns 404.</summary>
    Removed,
}
