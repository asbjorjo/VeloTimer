namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>One public profile's personal best; speed is metres per second.</summary>
public sealed record HallOfFameTimeDTO(string ProfileName, TimeSpan Duration, double SpeedMetresPerSecond, Guid FacilityId);

/// <summary>One public profile's valid laps (at each facility's lap) and their distance in metres.</summary>
public sealed record HallOfFameLapsDTO(string ProfileName, long LapCount, double TotalDistanceMetres);

/// <summary>A fixed top-ten leaderboard. An unavailable item is distinct from an empty leaderboard.</summary>
public sealed record HallOfFameDTO(bool IsAvailable, IReadOnlyList<HallOfFameTimeDTO> Times, IReadOnlyList<HallOfFameLapsDTO> Laps);

/// <summary>Validated all-time leaderboard selection; null facility means all facilities.</summary>
public sealed record HallOfFameRequest(string Category, Guid? FacilityId = null);

public static partial class HallOfFameQuery
{
    public const int Limit = 10;
    public const string Path = "/api/statistics/hall-of-fame";

    /// <summary>Lap times at each facility's lap: the configuration from its active layout's lap line to itself.</summary>
    public const string LapCategory = "lap";

    /// <summary>Lap totals at each facility's lap.</summary>
    public const string LapsCategory = "laps";

    /// <summary>
    /// The categories the Hall of Fame page offers. Times categories other than the lap are statistics items'
    /// <c>HallOfFameCategory</c> slugs, so any well-formed slug is accepted; this list keeps today's track cycling
    /// tabs until categories are listed per sport.
    /// </summary>
    public static IReadOnlyList<string> Categories { get; } = Array.AsReadOnly(new[] { LapCategory, "200m", "1000m", "3000m", "4000m", LapsCategory });

    /// <summary>A category slug: 1 to 32 lowercase letters, digits or hyphens, starting with a letter or digit.</summary>
    public static bool IsCategorySlug(string? value) => value is not null && CategorySlug().IsMatch(value);

    /// <summary>The lap categories, which no item may carry.</summary>
    public static bool IsLapCategory(string? value) => value is LapCategory or LapsCategory;

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9][a-z0-9-]{0,31}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex CategorySlug();

    public static bool TryParse(IReadOnlyDictionary<string, string?> values,
        out HallOfFameRequest request, out Dictionary<string, string[]> errors)
    {
        errors = new(StringComparer.Ordinal);
        foreach (var key in values.Keys.Where(key => key is not ("category" or "facilityId")))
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
        request = new(category ?? "", facility);
        return errors.Count == 0;
    }

    public static Dictionary<string, string?> ToQuery(HallOfFameRequest request)
    {
        var values = new Dictionary<string, string?> { ["category"] = request.Category };
        if (request.FacilityId.HasValue) values["facilityId"] = request.FacilityId.Value.ToString("D");
        if (!TryParse(values, out _, out _)) throw new ArgumentException("Invalid Hall of Fame selection.", nameof(request));
        return values;
    }
}
