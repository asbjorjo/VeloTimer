using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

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
    internal int MaxAge => Age?.MaxAge ?? 10_000;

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
