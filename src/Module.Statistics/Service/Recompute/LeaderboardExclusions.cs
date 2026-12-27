using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Service.Recompute;

/// <summary>Marks entries that overlap an excluded period at their facility (docs/leaderboard-exclusions-plan.md). Pure.</summary>
public static class LeaderboardExclusions
{
    /// <summary>
    /// Riders just before and after the period are recomputed too: an entry can span a short period without one of its
    /// transponder's passings falling inside it, and the facility request finds transponders by their passings.
    /// </summary>
    public static readonly TimeSpan RecomputeMargin = TimeSpan.FromMinutes(15);

    /// <summary>The kinds of the periods the entry's [start, end] has any part inside.</summary>
    private static IEnumerable<LeaderboardExclusionKind> Overlapping(Guid facilityId, DateTime start, DateTime end,
        IEnumerable<LeaderboardExclusion> periods) =>
        periods.Where(p => p.FacilityId == facilityId && p.StartsAtUtc < end && p.EndsAtUtc > start).Select(p => p.Kind);

    /// <summary>The kind shown on the entry, or None. Where periods overlap, a race wins over a derny and a derny over the rest.</summary>
    public static LeaderboardExclusionKind Of(Guid facilityId, DateTime start, DateTime end, IEnumerable<LeaderboardExclusion> periods) =>
        Overlapping(facilityId, start, end, periods).Order().FirstOrDefault();

    /// <summary>The entry overlaps a period marked as a derny session.</summary>
    public static bool IsDerny(Guid facilityId, DateTime start, DateTime end, IEnumerable<LeaderboardExclusion> periods) =>
        Overlapping(facilityId, start, end, periods).Contains(LeaderboardExclusionKind.Derny);

    /// <summary>What a result carries to its readers: null when it counts.</summary>
    public static LeaderboardExclusionKind? Shown(this LeaderboardExclusionKind kind) =>
        kind == LeaderboardExclusionKind.None ? null : kind;
}
