using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>
/// Derny-paced marking (docs/derny-paced-plan.md). Pure: derives a derny's on-track periods from its sessions, diffs
/// them against the stored ones, and tells whether an entry overlaps one.
/// </summary>
public static class DernyPacing
{
    /// <summary>Derny passings further apart than this end its period on track (it left the track).</summary>
    public static readonly TimeSpan DefaultGap = TimeSpan.FromMinutes(2);

    /// <summary>A changed stretch of on-track time at a facility; the entries overlapping it need re-marking.</summary>
    public sealed record Span(Guid FacilityId, DateTime From, DateTime To);

    public sealed record Plan(IReadOnlyList<DernyPresence> Inserts, IReadOnlyList<DernyPresence> Deletes,
        IReadOnlyList<Span> Changed);

    /// <summary>
    /// The periods the transponder was on track at the facilities where it is a derny: runs of passings in one session
    /// with no gap longer than <paramref name="gap"/>. A single passing is a period of one instant.
    /// </summary>
    public static IReadOnlyList<DernyPresence> Presences(IEnumerable<SessionPassings> sessions,
        IReadOnlySet<Guid> dernyFacilities, TimeSpan gap)
    {
        var presences = new List<DernyPresence>();
        foreach (var session in sessions.Where(s => dernyFacilities.Contains(s.FacilityId)))
        {
            var start = session.Passings[0].Time;
            var end = start;
            foreach (var passing in session.Passings.Skip(1))
            {
                if (passing.Time - end > gap)
                {
                    presences.Add(Presence(session, start, end));
                    start = passing.Time;
                }
                end = passing.Time;
            }
            presences.Add(Presence(session, start, end));
        }
        return presences;
    }

    private static DernyPresence Presence(SessionPassings session, DateTime start, DateTime end) =>
        new() { TransponderId = session.TransponderId, FacilityId = session.FacilityId, TimeStart = start, TimeEnd = end };

    /// <summary>
    /// What to insert and delete to make the stored periods (tracked) match the derived ones, and the spans whose
    /// marking changed. A period that kept its start and moved its end changes only between the two ends, so a derny
    /// riding on only queues the riders seen since its previous passing.
    /// </summary>
    public static Plan Diff(IEnumerable<DernyPresence> stored, IEnumerable<DernyPresence> derived)
    {
        static (Guid, Guid, DateTime) Key(DernyPresence p) => (p.TransponderId, p.FacilityId, p.TimeStart);
        var current = stored.ToDictionary(Key);
        var inserts = new List<DernyPresence>();
        var changed = new List<Span>();
        var seen = new HashSet<(Guid, Guid, DateTime)>();
        foreach (var presence in derived)
        {
            if (!seen.Add(Key(presence))) continue;
            if (!current.TryGetValue(Key(presence), out var existing))
            {
                inserts.Add(presence);
                changed.Add(new(presence.FacilityId, presence.TimeStart, presence.TimeEnd));
                continue;
            }
            if (existing.TimeEnd == presence.TimeEnd) continue;
            changed.Add(new(presence.FacilityId, Min(existing.TimeEnd, presence.TimeEnd), Max(existing.TimeEnd, presence.TimeEnd)));
            existing.TimeEnd = presence.TimeEnd;
        }
        var deletes = current.Where(pair => !seen.Contains(pair.Key)).Select(pair => pair.Value).ToList();
        changed.AddRange(deletes.Select(p => new Span(p.FacilityId, p.TimeStart, p.TimeEnd)));
        return new(inserts, deletes, changed);
    }

    /// <summary>The entry's [start, end] overlaps a period the derny was on track at the same facility (ends included).</summary>
    public static bool IsPaced(Guid facilityId, DateTime start, DateTime end, IEnumerable<DernyPresence> presences) =>
        presences.Any(p => p.FacilityId == facilityId && p.TimeStart <= end && p.TimeEnd >= start);

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
}
