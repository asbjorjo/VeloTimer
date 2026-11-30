using VeloTime.Module.Facilities.Interface;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>IANA zone ids the host knows, for time-zone pickers (facilities and info screens).</summary>
public static class IanaTimeZones
{
    public static IReadOnlyList<string> All { get; } = TimeZoneInfo.GetSystemTimeZones()
        .Select(zone => zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : null)
        .Where(id => id is not null && FacilityTimeZone.IsValid(id)).Select(id => id!)
        .Append("UTC").Append(FacilityTimeZone.Default).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Zones containing the text; spaces match underscores ("New York" finds America/New_York).</summary>
    public static Task<IEnumerable<string>> Search(string? text, CancellationToken _ = default) => Task.FromResult(string.IsNullOrWhiteSpace(text)
        ? All.AsEnumerable()
        : All.Where(zone => zone.Contains(text.Trim().Replace(' ', '_'), StringComparison.OrdinalIgnoreCase)));

    /// <summary>The zone, or null when the id is unknown here.</summary>
    public static TimeZoneInfo? Find(string? id) =>
        FacilityTimeZone.IsValid(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id!, out var zone) ? zone : null;

    /// <summary>
    /// The first instant of the local day containing <paramref name="now"/>, in UTC. A midnight in a DST gap moves to
    /// the first valid local time after it; an ambiguous one takes the earlier instant (as info screens do).
    /// </summary>
    public static DateTimeOffset StartOfDay(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(now, zone).Date, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 60) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
