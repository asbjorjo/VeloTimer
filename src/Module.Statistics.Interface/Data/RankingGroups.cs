namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// A rider's own ranking details: the date of birth and the category (gender) used to place them in gendered and
/// age-grouped rankings (docs/ranking-groups-plan.md). Both are optional and only the rider reads them; public
/// rankings reveal only that a rider falls in the selected group.
/// </summary>
/// <param name="BirthDate">
/// The rider's date of birth, or null when unset. Age groups use only its year: the UCI race age is the year of the
/// ride minus the birth year.
/// </param>
/// <param name="Gender">A <see cref="RankingGroups.Genders"/> value, or null when unset.</param>
/// <param name="ShowBirthday">
/// Whether public info screens show a birthday flag next to the rider's name on their birthday (issue #406). On by
/// default; only the flag is public, never the date or the age, and private riders and riders without a date of birth
/// are never flagged.
/// </param>
public sealed record RankingProfileDTO(DateOnly? BirthDate, string? Gender, bool ShowBirthday = true);

/// <summary>Whether the signed-in rider's name and results show in public statistics.</summary>
/// <param name="IsPublic">
/// True when public leaderboards, Hall of Fame, info screens and timing views show the rider by name; false hides the
/// rider from them ("Private rider" where a name is needed). The rider and their coaches still see everything.
/// </param>
public sealed record ProfileVisibilityDTO(bool IsPublic);

/// <summary>An age group: riders whose race age (the year of the ride minus their birth year) is within [Min, Max].</summary>
/// <param name="Slug">The group's query value, such as <c>junior</c> or <c>40-49</c>.</param>
/// <param name="MinAge">The youngest race age in the group.</param>
/// <param name="MaxAge">The oldest race age in the group, or null for an open-ended group.</param>
public sealed record AgeGroup(string Slug, int MinAge, int? MaxAge);

/// <summary>The gender categories and age groups that rankings filter by.</summary>
public static class RankingGroups
{
    public const string Female = "Female";
    public const string Male = "Male";

    /// <summary>The gender categories, in page order.</summary>
    public static IReadOnlyList<string> Genders { get; } = Array.AsReadOnly(new[] { Female, Male });

    /// <summary>The earliest accepted date of birth.</summary>
    public static DateOnly MinBirthDate { get; } = new(1900, 1, 1);

    /// <summary>
    /// UCI-style groups by race age with ten-year masters bands (owner decision 2026-12-08): under 17, junior 17-18,
    /// under 23 19-22, senior 23-29, then masters 30-39, 40-49, 50-59, 60-69 and 70 and over.
    /// </summary>
    public static IReadOnlyList<AgeGroup> AgeGroups { get; } = Array.AsReadOnly(
    [
        new AgeGroup("u17", 0, 16),
        new AgeGroup("junior", 17, 18),
        new AgeGroup("u23", 19, 22),
        new AgeGroup("senior", 23, 29),
        .. Enumerable.Range(0, 4).Select(band => new AgeGroup($"{30 + band * 10}-{39 + band * 10}", 30 + band * 10, 39 + band * 10)),
        new AgeGroup("70+", 70, null),
    ]);

    public static bool IsGender(string? value) => value is Female or Male;

    public static AgeGroup? FindAgeGroup(string? slug) =>
        slug is null ? null : AgeGroups.FirstOrDefault(group => group.Slug == slug);

    /// <summary>The UCI race age: the age the rider turns during <paramref name="year"/>.</summary>
    public static int RaceAge(int birthYear, int year) => year - birthYear;

    /// <summary>The group a race age falls in, or null for a negative age.</summary>
    public static AgeGroup? AgeGroupOf(int raceAge) =>
        AgeGroups.FirstOrDefault(group => raceAge >= group.MinAge && (group.MaxAge is not { } max || raceAge <= max));

    /// <summary>Whether a date of birth is accepted on <paramref name="today"/>: from 1 January 1900 to today.</summary>
    public static bool IsBirthDate(DateOnly? value, DateOnly today) =>
        value is null || value >= MinBirthDate && value <= today;
}
