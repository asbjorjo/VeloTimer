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

/// <summary>A facility's official opening (<c>Facility.OpeningDate</c>) as the instant official statistics start.</summary>
public static class FacilityOpening
{
    public static DateOnly Earliest { get; } = new(2000, 1, 1);
    public static DateOnly Latest { get; } = new(2100, 12, 31);

    public static bool IsValid(DateOnly? date) => date is not { } value || value >= Earliest && value <= Latest;

    /// <summary>
    /// Local midnight of <paramref name="date"/> in the IANA zone, as UTC, rounded up to a whole UTC hour so the hourly
    /// statistics rollups split exactly at it (only zones with a half-hour offset move, by 30 or 45 minutes). A midnight
    /// in a daylight saving gap moves to the first valid time after it; an ambiguous one takes the earlier instant.
    /// </summary>
    public static DateTimeOffset OfficialFromUtc(DateOnly date, string timeZone)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 60) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        var utc = new DateTimeOffset(local, offset).ToUniversalTime();
        var floor = new DateTimeOffset(utc.Ticks - utc.Ticks % TimeSpan.TicksPerHour, TimeSpan.Zero);
        return floor == utc ? utc : floor.AddHours(1);
    }
}
