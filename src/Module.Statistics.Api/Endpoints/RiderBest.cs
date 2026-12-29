using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Each public rider's best valid entry of an item (shortest duration, then earliest end, then id), for all time or a
/// UTC window [from, to), at one facility or across the visible facilities. One correlated LIMIT 1 probe per
/// (rider, facility) pair walks <c>ix_statistics_entry_rider_best</c> (item, rider, facility, duration, time_end, id)
/// in duration order and stops at the first entry inside the window, so the cost grows with riders and facilities,
/// not with the item's history or the window's length. Ranking every entry in a season window, or reading a rider's
/// whole history at every facility to filter the window afterwards, is what timed out info-screen panels.
/// The pairs come from the trigger-kept <see cref="StatisticsEntryTotal"/> rows (PostgreSQL) or the entries (SQLite,
/// which has no triggers).
/// </summary>
internal static class RiderBest
{
    /// <summary>The best entry of every (public rider, facility) pair in scope; callers keep each rider's best.</summary>
    internal static IQueryable<StatisticsEntry> PerRiderAndFacility(StatisticsDbContext storage, Guid itemId,
        Guid? facilityId, FacilityScope facilities, OfficialStarts official, DateTime? from = null, DateTime? to = null,
        TimeSpan? below = null, bool excludeDernyPaced = false, RankingFilter? ranking = null,
        IQueryable<StatsProfile>? riders = null)
    {
        // Keys as scalar subqueries, so the probe compares the index columns directly.
        var itemKey = storage.Set<StatisticsItem>().Where(item => item.Id == itemId).Select(item => item.Key);
        var entries = storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => entry.StatisticsItemKey == itemKey.First() && entry.IsValid);
        if (from is { } start) entries = entries.Where(entry => entry.TimeEnd >= start);
        if (to is { } end) entries = entries.Where(entry => entry.TimeEnd < end);
        if (below is { } fasterThan) entries = entries.Where(entry => entry.Duration < fasterThan);
        // Residual filters on the same probe: it walks past a rider's times in periods the facility left out of
        // leaderboards (docs/leaderboard-exclusions-plan.md) and past derny-paced times to their first one that counts.
        entries = entries.Where(entry => entry.LeaderboardExclusion == LeaderboardExclusionKind.None);
        if (excludeDernyPaced) entries = entries.Where(entry => !entry.DernyPaced);
        // Public boards: a residual filter that walks past times ridden before a facility's opening.
        entries = official.Official(entries);

        ranking ??= RankingFilter.Open;
        IQueryable<RiderPair> pairs;
        if (storage.Database.IsNpgsql())
        {
            pairs = storage.Set<StatisticsEntryTotal>().AsNoTracking().Where(total =>
                    total.StatisticsItemKey == itemKey.First() && total.EntryCount > 0)
                .InFacilities(storage, facilityId, facilities, total => total.FacilityKey)
                .Select(total => new RiderPair { UserId = total.StatsProfileUserId, FacilityKey = total.FacilityKey });
        }
        else
        {
            var scoped = entries.Where(entry => entry.StatsProfile != null && entry.StatsProfile.IsPublic).Visible(facilities);
            if (facilityId is { } facility) scoped = scoped.Where(entry => entry.Facility.Id == facility);
            pairs = scoped.Select(entry => new { UserId = entry.StatsProfileUserId!.Value, entry.FacilityKey }).Distinct()
                .Select(rider => new RiderPair { UserId = rider.UserId, FacilityKey = rider.FacilityKey });
        }
        IQueryable<Guid?> bestIds;
        if (ranking.Age is not null)
        {
            // Only results ridden while the rider was in the age group (RankingFilter.RidersInGroup).
            var ridersInGroup = ranking.RidersInGroup(storage,
                storage.Set<StatisticsEntryHour>().Where(hour => hour.StatisticsItemKey == itemKey.First()));
            bestIds = from pair in pairs
                      join rider in ridersInGroup on pair.UserId equals rider.UserId
                      select entries
                          .Where(entry => entry.StatsProfileUserId == pair.UserId && entry.FacilityKey == pair.FacilityKey &&
                              entry.TimeEnd >= rider.From && entry.TimeEnd < rider.Until)
                          .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                          .Select(entry => (Guid?)entry.Id)
                          .FirstOrDefault();
        }
        else
        {
            // The ranking's riders: public, in its gender. A challenge names its riders instead, private ones included.
            var profiles = riders ?? ranking.Profiles(storage.Set<StatsProfile>().AsNoTracking());
            bestIds = from pair in pairs
                      join profile in profiles on pair.UserId equals profile.UserId
                      select entries
                          .Where(entry => entry.StatsProfileUserId == pair.UserId && entry.FacilityKey == pair.FacilityKey)
                          .OrderBy(entry => entry.Duration).ThenBy(entry => entry.TimeEnd).ThenBy(entry => entry.Id)
                          .Select(entry => (Guid?)entry.Id)
                          .FirstOrDefault();
        }
        return storage.Set<StatisticsEntry>().AsNoTracking().Where(entry => bestIds.Contains(entry.Id));
    }

    /// <summary>A (rider, facility) pair to probe.</summary>
    private sealed class RiderPair
    {
        public Guid UserId { get; init; }
        public short FacilityKey { get; init; }
    }

    /// <summary>One rider's best entry, with what leaderboards and Hall of Fame show.</summary>
    internal sealed record Best(Guid EntryId, Guid UserId, string ProfileName, TimeSpan Duration, double Speed,
        DateTime TimeEnd, Guid FacilityId, bool DernyPaced);

    /// <summary>
    /// Each public rider's single best entry in scope, best first, at most <paramref name="limit"/>. The per-pair
    /// candidates (at most riders × facilities rows) are reduced to one per rider in memory, so no query ranks entries
    /// with a window function. <paramref name="below"/> and <paramref name="above"/> keep only riders whose best is
    /// strictly faster or slower than them: below bounds the probe (the best under a bound is the best overall, if
    /// any), above filters the reduced bests, so a rider with a faster best is left out rather than shown with a
    /// slower entry. <paramref name="riders"/> replaces the public profiles (PostgreSQL only).
    /// </summary>
    internal static async Task<List<Best>> PerRiderAsync(StatisticsDbContext storage, Guid itemId, Guid? facilityId,
        FacilityScope facilities, OfficialStarts official, int limit, CancellationToken cancellationToken, DateTime? from = null, DateTime? to = null,
        TimeSpan? below = null, TimeSpan? above = null, bool excludeDernyPaced = false, RankingFilter? ranking = null,
        IQueryable<StatsProfile>? riders = null)
    {
        var probes = PerRiderAndFacility(storage, itemId, facilityId, facilities, official, from, to, below, excludeDernyPaced, ranking, riders)
            .Select(entry => new Best(entry.Id, entry.StatsProfileUserId!.Value, entry.StatsProfile!.ProfileName,
                entry.Duration, entry.Speed, entry.TimeEnd, entry.Facility.Id, entry.DernyPaced));
        var candidates = await (ranking ?? RankingFilter.Open).ProbeAsync(storage, probes, cancellationToken,
            period: from is not null || to is not null);
        return candidates
            .GroupBy(best => best.UserId)
            .Select(group => group.OrderBy(best => best.Duration).ThenBy(best => best.TimeEnd).ThenBy(best => best.EntryId).First())
            .Where(best => above is not { } slowerThan || best.Duration > slowerThan)
            .OrderBy(best => best.Duration).ThenBy(best => best.TimeEnd).ThenBy(best => best.EntryId)
            .Take(limit)
            .ToList();
    }
}
