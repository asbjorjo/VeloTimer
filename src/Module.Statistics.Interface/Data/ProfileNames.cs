namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>The signed-in rider's own statistics display name.</summary>
/// <param name="Name">
/// The name public leaderboards, the Hall of Fame, info screens and timing views show for the rider while their
/// statistics are public.
/// </param>
/// <param name="IsDefault">
/// True while the rider has not chosen a name: the profile is missing or still carries the placeholder the Statistics
/// processor gives a new rider (<see cref="ProfileNames.Placeholder"/>). Ignored on save.
/// </param>
public sealed record ProfileNameDTO(string Name, bool IsDefault = false);

/// <summary>Rules for statistics display names, shared by the Statistics API, the BFF and the browser.</summary>
public static class ProfileNames
{
    /// <summary>The shortest name a rider may choose, after <see cref="Normalize"/>.</summary>
    public const int MinLength = 2;

    /// <summary>The longest name a rider may choose, after <see cref="Normalize"/>; long names do not fit info screens.</summary>
    public const int MaxLength = 40;

    /// <summary>The name a new profile gets until the rider chooses one.</summary>
    public static string Placeholder(Guid userId) => $"Rider {userId:D}";

    /// <summary>Whether <paramref name="name"/> is the placeholder of <paramref name="userId"/>.</summary>
    public static bool IsPlaceholder(Guid userId, string? name) => string.Equals(name, Placeholder(userId), StringComparison.Ordinal);

    /// <summary>Trims the name and collapses each run of whitespace to one space.</summary>
    public static string Normalize(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>
    /// Whether the normalized name is <see cref="MinLength"/> to <see cref="MaxLength"/> characters long, has no
    /// control or format characters and is not another rider's placeholder.
    /// </summary>
    public static bool IsValid(string? name)
    {
        var normalized = Normalize(name);
        return normalized.Length is >= MinLength and <= MaxLength &&
               !normalized.Any(character => char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format) &&
               !(normalized.StartsWith("Rider ", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(normalized.AsSpan(6), out _));
    }
}
