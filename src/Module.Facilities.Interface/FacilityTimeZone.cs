namespace VeloTime.Module.Facilities.Interface;

/// <summary>
/// A facility's IANA time zone (for example <c>Europe/Oslo</c>). Backend times stay UTC; the zone is only used at
/// user-facing boundaries, such as where a facility's local day starts. Not dated: a facility does not move between
/// zones, and rule changes come with the IANA database.
/// </summary>
public static class FacilityTimeZone
{
    /// <summary>The zone existing facilities were given, and the default the admin editor offers.</summary>
    public const string Default = "Europe/Oslo";

    public const int MaximumLength = 64;

    /// <summary>True for IANA ids the host knows (tzdata). Windows ids are refused.</summary>
    public static bool IsValid(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaximumLength) return false;
        if (id is "UTC" or "Etc/UTC") return true;
        if (!id.Contains('/') || id.Any(char.IsWhiteSpace)) return false;
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId;
    }
}
