using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// A gendered and/or age-grouped ranking (docs/ranking-groups-plan.md): only public riders with the selected
/// <see cref="Gender"/>, and only results ridden at a race age (the result's UTC year minus the rider's birth year)
/// inside <see cref="Age"/>. Riders without the detail a filter needs are left out of that filter's rankings.
/// </summary>
internal sealed record RankingFilter(string? Gender, AgeGroup? Age)
{
    /// <summary>An open ranking: every public rider, every result.</summary>
    internal static RankingFilter Open { get; } = new(null, null);

    internal bool IsOpen => Gender is null && Age is null;

    /// <summary>The youngest race age in scope; 0 when open.</summary>
    internal int MinAge => Age?.MinAge ?? 0;

    /// <summary>The oldest race age in scope; a value no rider reaches when open-ended.</summary>
    internal int MaxAge => Age?.MaxAge ?? 1_000;

    /// <summary>A part of a cache key; empty for an open ranking, so open boards keep their keys.</summary>
    internal string CacheKey => IsOpen ? "" : $":g={Gender ?? "*"}:a={Age?.Slug ?? "*"}";

    internal static RankingFilter Of(HallOfFameRequest request) =>
        new(request.Gender, RankingGroups.FindAgeGroup(request.AgeGroup));

    /// <summary>Public profiles in the ranking's gender with the date of birth an age group needs.</summary>
    internal IQueryable<StatsProfile> Profiles(IQueryable<StatsProfile> profiles)
    {
        profiles = profiles.Where(profile => profile.IsPublic);
        if (Gender is { } gender) profiles = profiles.Where(profile => profile.Gender == gender);
        if (Age is not null) profiles = profiles.Where(profile => profile.BirthDate != null);
        return profiles;
    }

    /// <summary>
    /// <see cref="Profiles"/> of an age group with the UTC time each rider spends in it, for the per-rider LIMIT 1
    /// probes. A probe compares <c>time_end</c> with the window, never the entry's year with the birth year: a range
    /// on the column is checked inside the best-time indexes, while an expression over it makes PostgreSQL fetch the
    /// row of every entry it walks past. Riders who were never in the group while <paramref name="hours"/> (the
    /// item's rollup, kept on PostgreSQL only) has results are left out, because their probe would walk their whole
    /// history without a match.
    /// </summary>
    internal IQueryable<RiderInGroup> RidersInGroup(StatisticsDbContext storage, IQueryable<StatisticsEntryHour> hours)
    {
        if (Age is null) throw new InvalidOperationException("Only an age group has a window per rider.");
        var (min, max, thisYear) = (MinAge, MaxAge, DateTime.UtcNow.Year);
        var profiles = Profiles(storage.Set<StatsProfile>().AsNoTracking())
            .Where(profile => thisYear - profile.BirthDate!.Value.Year >= min);
        Expression<Func<StatsProfile, RiderInGroup>> window;
        if (storage.Database.IsNpgsql())
        {
            profiles = profiles.Where(profile =>
                hours.Min(hour => (DateTime?)hour.HourStart)!.Value.Year - profile.BirthDate!.Value.Year <= max);
            // Explicitly UTC: adding years to a timestamptz would follow the session's time zone.
            window = profile => new RiderInGroup
            {
                UserId = profile.UserId,
                From = new DateTime(profile.BirthDate!.Value.Year + min, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                Until = new DateTime(profile.BirthDate.Value.Year + max + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };
        }
        else
        {
            // SQLite cannot translate the DateTime constructor.
            var epoch = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            window = profile => new RiderInGroup
            {
                UserId = profile.UserId,
                From = epoch.AddYears(profile.BirthDate!.Value.Year + min - 2000),
                Until = epoch.AddYears(profile.BirthDate.Value.Year + max + 1 - 2000)
            };
        }
        return profiles.Select(window);
    }

    /// <summary>A rider and the UTC time [From, Until) in which their results count in the age group.</summary>
    internal sealed class RiderInGroup
    {
        public Guid UserId { get; init; }
        public DateTime From { get; init; }
        public DateTime Until { get; init; }
    }

    /// <summary>
    /// Entries of public riders in the ranking: the gender on the linked profile, and a race age in the group in the
    /// year each entry ended.
    /// </summary>
    internal IQueryable<StatisticsEntry> Entries(IQueryable<StatisticsEntry> entries)
    {
        entries = entries.Where(entry => entry.StatsProfile != null && entry.StatsProfile.IsPublic);
        if (Gender is { } gender) entries = entries.Where(entry => entry.StatsProfile!.Gender == gender);
        if (Age is not null)
        {
            var (min, max) = (MinAge, MaxAge);
            entries = entries.Where(entry => entry.StatsProfile!.BirthDate != null &&
                entry.TimeEnd.Year - entry.StatsProfile.BirthDate.Value.Year >= min &&
                entry.TimeEnd.Year - entry.StatsProfile.BirthDate.Value.Year <= max);
        }
        return entries;
    }
}
