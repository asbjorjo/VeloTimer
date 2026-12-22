using VeloTime.Module.Statistics.Interface.Messages;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>
/// Which session changes of one recompute become <see cref="RidingSessionChangedV1"/> events (docs/session-export-plan.md,
/// phase 3). Only sessions with an owner count. A new session is announced once; after that an open session grows
/// quietly (every live passing changes it), and only a change to a session that had closed, or a new owner, is
/// announced again. Consumers waiting for a session to close read it again when it closes.
/// </summary>
public static class RidingSessionChanges
{
    /// <param name="plan">The session diff.</param>
    /// <param name="sessions">The derived sessions of the recompute.</param>
    /// <param name="samples">The sample diff: a closed session whose samples changed while its summary stayed the same
    /// (distances shifting between segments) is announced too, since an exported file would no longer match.</param>
    /// <param name="now">The recompute time.</param>
    public static IReadOnlyList<RidingSessionChangedV1> Select(RecomputeDiff.Plan<RidingSession> plan, DateTime now,
        IEnumerable<RidingSession>? sessions = null, RecomputeDiff.Plan<Sample>? samples = null)
    {
        var events = new List<RidingSessionChangedV1>();
        foreach (var session in plan.Inserts)
            if (session.StatsProfileUserId is { } owner) events.Add(Event(session, owner, RidingSessionChange.Created, now));
        // A session merged into another (or emptied) keeps no ID to read: exports of it are out of date as they stand.
        foreach (var session in plan.Deletes)
            if (session.StatsProfileUserId is { } owner) events.Add(Event(session, owner, RidingSessionChange.Removed, now));
        foreach (var (before, after) in plan.Changes)
        {
            if (after.StatsProfileUserId is not { } owner) continue;
            if (before.StatsProfileUserId != owner) events.Add(Event(after, owner, RidingSessionChange.OwnerChanged, now));
            else if (ClosesAt(before) <= now) events.Add(Event(after, owner, RidingSessionChange.Updated, now));
        }
        if (sessions is not null && samples is { TouchedSessions.Count: > 0 })
        {
            var handled = plan.Inserts.Select(s => s.Id).Concat(plan.Changes.Select(c => c.After.Id)).ToHashSet();
            foreach (var session in sessions)
                if (session.StatsProfileUserId is { } owner && samples.TouchedSessions.Contains(session.Id)
                    && handled.Add(session.Id) && ClosesAt(session) <= now)
                    events.Add(Event(session, owner, RidingSessionChange.Updated, now));
        }
        return events;
    }

    /// <summary>
    /// The events for a device recording uploaded to, added to or deleted from <paramref name="sessions"/>
    /// (api/device-recording-contract.md "Change events"): <see cref="RidingSessionChange.Updated"/> for each owned session
    /// that has closed. An open session is read again when it closes anyway.
    /// </summary>
    public static IReadOnlyList<RidingSessionChangedV1> DeviceDataChanged(IEnumerable<RidingSession> sessions, DateTime now) =>
        sessions.Where(session => session.StatsProfileUserId is not null && ClosesAt(session) <= now)
            .Select(session => Event(session, session.StatsProfileUserId!.Value, RidingSessionChange.Updated, now))
            .ToList();

    /// <summary>When the session closes if no passing follows.</summary>
    public static DateTime ClosesAt(RidingSession session) => session.TimeEnd + session.SessionGap;

    private static RidingSessionChangedV1 Event(RidingSession session, Guid owner, RidingSessionChange change, DateTime now) => new(
        Guid.CreateVersion7(), session.Id, owner, session.FacilityId, Utc(session.TimeStart), Utc(session.TimeEnd), Utc(ClosesAt(session)),
        change, Utc(now));

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
