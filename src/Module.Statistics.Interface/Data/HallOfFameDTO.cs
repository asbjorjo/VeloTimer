namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>One public profile's personal best; speed is metres per second.</summary>
public sealed record HallOfFameTimeDTO(string ProfileName, TimeSpan Duration, double SpeedMetresPerSecond, Guid FacilityId);

/// <summary>One public profile's valid laps (at each facility's lap) and their distance in metres.</summary>
public sealed record HallOfFameLapsDTO(string ProfileName, long LapCount, double TotalDistanceMetres);

/// <summary>A fixed top-ten leaderboard. An unavailable item is distinct from an empty leaderboard.</summary>
public sealed record HallOfFameDTO(bool IsAvailable, IReadOnlyList<HallOfFameTimeDTO> Times, IReadOnlyList<HallOfFameLapsDTO> Laps);

/// <summary>
/// Validated all-time leaderboard selection; null facility means all facilities. The sport (a Facilities <c>SportType</c>
/// name) picks the item ranking in the category and, without a facility, the facilities compared; null means the
/// facility's current sport, or track cycling without a facility. <paramref name="Gender"/> (a
/// <see cref="RankingGroups.Genders"/> value) and <paramref name="AgeGroup"/> (a <see cref="RankingGroups.AgeGroups"/>
/// slug) keep only riders in that group; an age group counts each result at the rider's race age in its year.
/// </summary>
public sealed record HallOfFameRequest(string Category, Guid? FacilityId = null, string? Sport = null,
    string? Gender = null, string? AgeGroup = null);

/// <summary>The Hall of Fame categories of one sport, in page order: the lap first, item categories by distance, lap totals last.</summary>
public sealed record HallOfFameCategoriesDTO(string Sport, IReadOnlyList<string> Categories);

public static partial class HallOfFameQuery
{
    public const int Limit = 10;
    public const string Path = "/api/statistics/hall-of-fame";
    public const string CategoriesPath = "/api/statistics/hall-of-fame/categories";

    /// <summary>Lap times at each facility's lap: the configuration from its active layout's lap line to itself.</summary>
    public const string LapCategory = "lap";

    /// <summary>Lap totals at each facility's lap.</summary>
    public const string LapsCategory = "laps";

    /// <summary>
    /// The categories the Hall of Fame page offers. Times categories other than the lap are statistics items'
    /// <c>HallOfFameCategory</c> slugs, so any well-formed slug is accepted; this list keeps today's track cycling
    /// tabs until the page reads each sport's categories from <see cref="CategoriesPath"/>.
    /// </summary>
    public static IReadOnlyList<string> Categories { get; } = Array.AsReadOnly(new[] { LapCategory, "200m", "1000m", "3000m", "4000m", LapsCategory });

    /// <summary>A category slug: 1 to 32 lowercase letters, digits or hyphens, starting with a letter or digit.</summary>
    public static bool IsCategorySlug(string? value) => value is not null && CategorySlug().IsMatch(value);

    /// <summary>The lap categories, which no item may carry.</summary>
    public static bool IsLapCategory(string? value) => value is LapCategory or LapsCategory;

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9][a-z0-9-]{0,31}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex CategorySlug();

    /// <summary>A sport name's shape (1 to 32 ASCII letters); the API checks that it names a known sport.</summary>
    public static bool IsSportName(string? value) => value is not null && SportName().IsMatch(value);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z]{1,32}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SportName();

    public static bool TryParse(IReadOnlyDictionary<string, string?> values,
        out HallOfFameRequest request, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        foreach (var key in values.Keys.Where(key => key is not ("category" or "facilityId" or "sport" or "gender" or "ageGroup")))
            errors[key] = ["Unsupported Hall of Fame parameter."];
        var category = values.TryGetValue("category", out var selected) ? selected : LapCategory;
        if (!IsCategorySlug(category))
            errors["category"] = ["Select a category such as lap, 200m, 1000m, 3000m, 4000m or laps."];
        Guid? facility = null;
        if (values.TryGetValue("facilityId", out var id))
        {
            if (!Guid.TryParse(id, out var parsed) || parsed == Guid.Empty)
                errors["facilityId"] = ["Provide a nonempty facility ID."];
            else facility = parsed;
        }
        string? sport = null;
        if (values.TryGetValue("sport", out var sportName))
        {
            if (!IsSportName(sportName)) errors["sport"] = ["Select a sport such as TrackCycling."];
            else sport = sportName;
        }
        string? gender = null;
        if (values.TryGetValue("gender", out var genderName))
        {
            if (!RankingGroups.IsGender(genderName)) errors["gender"] = ["Select Female or Male."];
            else gender = genderName;
        }
        string? ageGroup = null;
        if (values.TryGetValue("ageGroup", out var ageGroupSlug))
        {
            if (RankingGroups.FindAgeGroup(ageGroupSlug) is null) errors["ageGroup"] = ["Select an age group such as junior or 40-49."];
            else ageGroup = ageGroupSlug;
        }
        request = new(category ?? "", facility, sport, gender, ageGroup);
        return errors.Count == 0;
    }

    public static Dictionary<string, string?> ToQuery(HallOfFameRequest request)
    {
        var values = new Dictionary<string, string?> { ["category"] = request.Category };
        if (request.FacilityId.HasValue) values["facilityId"] = request.FacilityId.Value.ToString("D");
        if (request.Sport is not null) values["sport"] = request.Sport;
        if (request.Gender is not null) values["gender"] = request.Gender;
        if (request.AgeGroup is not null) values["ageGroup"] = request.AgeGroup;
        if (!TryParse(values, out _, out _)) throw new ArgumentException("Invalid Hall of Fame selection.", nameof(request));
        return values;
    }
}
