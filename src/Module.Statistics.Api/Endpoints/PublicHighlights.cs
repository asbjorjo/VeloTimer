using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Request-time flags for public facility rows (issue #406): the rider's birthday and the best of the day, both for
/// "today" in the caller's time zone. Birth dates never leave this class; only the flag does.
/// </summary>
internal static class PublicHighlights
{
    /// <summary>Today in a zone: its date and its UTC bounds <c>[StartUtc, EndUtc)</c>.</summary>
    internal readonly record struct LocalDay(DateOnly Date, DateTime StartUtc, DateTime EndUtc);

    /// <summary>Today in the IANA zone, or null when no zone was asked for (no row is then flagged).</summary>
    internal static LocalDay? Today(string? timeZone, TimeProvider clock)
    {
        if (timeZone is null || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)) return null;
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        return new LocalDay(date, StartUtc(date, zone), StartUtc(date.AddDays(1), zone));
    }

    /// <summary>The UTC start of the local day (in the zone) that contains the UTC instant.</summary>
    internal static DateTime DayStartUtc(DateTime utc, TimeZoneInfo zone) =>
        StartUtc(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone)), zone);

    /// <summary>The first instant of a local date in UTC; a midnight skipped by a DST change starts at the next valid time.</summary>
    internal static DateTime StartUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(15);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>
    /// Whether <paramref name="today"/> is the birthday of someone born on <paramref name="birthDate"/>. Riders born on
    /// 29 February celebrate on 28 February in other years.
    /// </summary>
    internal static bool IsBirthday(DateOnly birthDate, DateOnly today) =>
        birthDate.Month == today.Month && birthDate.Day == today.Day ||
        birthDate is { Month: 2, Day: 29 } && today is { Month: 2, Day: 28 } && !DateTime.IsLeapYear(today.Year);

    /// <summary>
    /// The riders among <paramref name="userIds"/> whose birthday it is on <paramref name="today"/>: public profiles
    /// with a date of birth and the birthday flag turned on. Empty without a day. At most one row per shown rider.
    /// </summary>
    internal static async Task<HashSet<Guid>> BirthdaysAsync(StatisticsDbContext storage, IEnumerable<Guid> userIds,
        LocalDay? today, CancellationToken cancellationToken)
    {
        if (today is not { } day) return [];
        var ids = userIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        var candidates = await storage.Set<StatsProfile>().AsNoTracking()
            .Where(profile => ids.Contains(profile.UserId) && profile.IsPublic && profile.ShowBirthday && profile.BirthDate != null)
            .Select(profile => new { profile.UserId, BirthDate = profile.BirthDate!.Value })
            .ToListAsync(cancellationToken);
        return candidates.Where(profile => IsBirthday(profile.BirthDate, day.Date)).Select(profile => profile.UserId).ToHashSet();
    }
}
