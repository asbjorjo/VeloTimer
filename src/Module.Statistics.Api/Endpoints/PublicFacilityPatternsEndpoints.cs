using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// Anonymous reads of a published facility's usual patterns (docs/mcp-server-plan.md, "busy tracks and fast conditions";
/// api/statistics-public-patterns-contract.md): when the track is busy, and when the air is thin. Counts and air
/// density only, never names or ids. Hidden facilities answer 402 like every public facility read.
/// </summary>
internal static class PublicFacilityPatternsEndpoints
{
    /// <summary>Fewer weeks would let a single visit be read from the averages.</summary>
    internal const int MinimumBusyWeeks = 4;
    internal const int DefaultBusyWeeks = 8;
    internal static readonly TimeSpan DefaultConditionsPeriod = TimeSpan.FromDays(365);
    internal static readonly TimeSpan MaximumConditionsPeriod = TimeSpan.FromDays(400);
    internal const int FastestDays = 5;
    /// <summary>Hours with a density a day needs to be ranked among the fastest days.</summary>
    internal const int FastestDayMinimumHours = 12;

    internal static void MapPublicFacilityPatternsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/public/facilities/{facilityId:guid}").AllowAnonymous().WithTags(["PublicFacilityPatterns"]);
        group.MapGet("/busy-hours", GetBusyHours).WithName("GetPublicFacilityBusyHours")
            .WithSummary("Average riders on track at a published facility per local weekday and hour over the last whole weeks")
            .WithDescription($"Every session counts, private profiles and unowned transponders included, as counts only. `weeks` is {MinimumBusyWeeks} to {FacilityActivityEndpoints.MaximumHeatmapWeeks} (default {DefaultBusyWeeks}) whole weeks up to today's local midnight; a facility that opened later starts at the first local midnight after its opening, and has no hours until {MinimumBusyWeeks} whole weeks have passed. Averages are rounded to one decimal; hours that round to 0 are left out.")
            .Produces<PublicBusyHoursDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
        group.MapGet("/conditions-profile", GetConditionsProfile).WithName("GetPublicFacilityConditionsProfile")
            .WithSummary("Air density (kg/m³) at a published facility per local weekday and hour and per month over a period, with the fastest days")
            .WithDescription("The period is `from` to `to` (capped at now; default the last 365 days up to the current hour, at most 400 days). Lower air density means faster times. Show the attribution with the values.")
            .Produces<PublicConditionsProfileDTO>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status402PaymentRequired);
    }

    private static async Task<Results<Ok<PublicBusyHoursDTO>, ValidationProblem, ProblemHttpResult>> GetBusyHours(
        Guid facilityId, HttpContext http, StatisticsDbContext storage, FacilityGate gate, OfficialStartGate official,
        HybridCache cache, IConfiguration configuration, CancellationToken cancellationToken,
        int weeks = DefaultBusyWeeks, string timeZone = FacilityTimeZone.Default)
    {
        http.Response.Headers.CacheControl = "no-store";
        var errors = new Dictionary<string, string[]>();
        if (!FacilityTimeZone.IsValid(timeZone)) errors["timeZone"] = ["Use an IANA time zone id, for example Europe/Oslo."];
        if (weeks is < MinimumBusyWeeks or > FacilityActivityEndpoints.MaximumHeatmapWeeks)
            errors["weeks"] = [$"Use {MinimumBusyWeeks} to {FacilityActivityEndpoints.MaximumHeatmapWeeks} weeks."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        if (!await gate.AllowsAsync(facilityId, cancellationToken)) return FacilityInactive.Problem();

        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var now = Clock(http).GetUtcNow();
        // Whole local days, as the admin heatmap's weeks: every weekday counts the same number of times, and the
        // period is in the past, so its rows are reused with the admin view's.
        var toLocal = TimeZoneInfo.ConvertTime(now, zone).DateTime.Date;
        var fromLocal = toLocal.AddDays(-7 * weeks);
        // Like every public read, nothing before the facility's opening: the period then starts at the first local
        // midnight after it, and each cell divides by how often its weekday and hour falls in what is left.
        var opened = false;
        if (await official.AtAsync(facilityId, cancellationToken) is { } start)
        {
            var startLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(start, DateTimeKind.Utc), zone);
            var firstDay = startLocal == startLocal.Date ? startLocal : startLocal.Date.AddDays(1);
            if (firstDay > fromLocal) (fromLocal, opened) = (firstDay < toLocal ? firstDay : toLocal, true);
        }
        var (fromUtc, toUtc) = (LocalBuckets.ToUtc(fromLocal, zone), LocalBuckets.ToUtc(toLocal, zone));
        var whole = (int)((toLocal - fromLocal).TotalDays / 7);
        // Too short a period since opening would let a single visit be read: no hours then.
        if (whole < MinimumBusyWeeks)
            return TypedResults.Ok(new PublicBusyHoursDTO(facilityId, timeZone, whole, Utc(fromUtc), Utc(toUtc), []));
        var rows = await FacilityActivityEndpoints.HeatmapRowsAsync(storage, cache, configuration, facilityId, timeZone, zone,
            fromUtc, toUtc, fromLocal, toLocal, closed: true, cancellationToken);
        var occurrences = opened ? LocalBuckets.HourOccurrences(fromLocal, toLocal, zone) : null;
        var hours = rows
            .Select(row => new PublicBusyHourDTO(row.DayOfWeek, row.Hour, Math.Round((double)row.RiderHours /
                (occurrences is null ? weeks : Math.Max(1, occurrences.GetValueOrDefault((row.DayOfWeek, row.Hour)))), 1, MidpointRounding.AwayFromZero)))
            .Where(hour => hour.AverageRiders > 0)
            .OrderBy(hour => hour.DayOfWeek).ThenBy(hour => hour.Hour)
            .ToList();
        return TypedResults.Ok(new PublicBusyHoursDTO(facilityId, timeZone, opened ? whole : weeks, Utc(fromUtc), Utc(toUtc), hours));
    }

    private static async Task<Results<Ok<PublicConditionsProfileDTO>, ValidationProblem, ProblemHttpResult>> GetConditionsProfile(
        Guid facilityId, HttpContext http, StatisticsDbContext storage, FacilityGate gate, HybridCache cache,
        IConfiguration configuration, CancellationToken cancellationToken,
        DateTimeOffset? from = null, DateTimeOffset? to = null, string timeZone = FacilityTimeZone.Default)
    {
        http.Response.Headers.CacheControl = "no-store";
        var now = Clock(http).GetUtcNow();
        // Hours are the copy's unit: the default end is the start of the current hour, so repeated reads share a key.
        var end = to is { } given && given < now ? given : new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        var start = from ?? end - DefaultConditionsPeriod;
        var errors = new Dictionary<string, string[]>();
        if (!FacilityTimeZone.IsValid(timeZone)) errors["timeZone"] = ["Use an IANA time zone id, for example Europe/Oslo."];
        if (start >= end) errors["from"] = ["Use a from before to (and before now)."];
        else if (end - start > MaximumConditionsPeriod) errors["to"] = [$"Use at most {MaximumConditionsPeriod.TotalDays:0} days."];
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        if (!await gate.AllowsAsync(facilityId, cancellationToken)) return FacilityInactive.Problem();

        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var (fromUtc, toUtc) = (start.UtcDateTime, end.UtcDateTime);
        // The 30 days before the period too, for each hour's recent mean.
        var historyFrom = fromUtc - RiderConditionsEndpoints.ReferenceWindow;
        var rows = await FacilityActivityCache.GetOrComputeAsync(cache, configuration,
            $"conditions-profile:{facilityId:N}:{historyFrom.Ticks}:{toUtc.Ticks}", toUtc < now.UtcDateTime - TimeSpan.FromDays(1),
            token => storage.Set<FacilityConditionsHour>().AsNoTracking()
                .Where(hour => hour.FacilityId == facilityId && hour.HourStart >= historyFrom && hour.HourStart < toUtc && hour.AirDensity != null)
                .OrderBy(hour => hour.HourStart)
                .Select(hour => new ConditionsRow
                {
                    HourStart = hour.HourStart, AirDensity = hour.AirDensity!.Value, Estimated = hour.AirDensityEstimated,
                    TemperatureSource = hour.TemperatureSource, Environment = hour.Environment
                })
                .ToListAsync(token),
            cancellationToken);
        return TypedResults.Ok(Profile(facilityId, timeZone, zone, fromUtc, toUtc, rows));
    }

    internal static PublicConditionsProfileDTO Profile(Guid facilityId, string timeZone, TimeZoneInfo zone, DateTime fromUtc,
        DateTime toUtc, IReadOnlyList<ConditionsRow> rows)
    {
        var inPeriod = rows.Where(row => row.HourStart >= fromUtc && row.HourStart < toUtc)
            .Select(row => (Row: row, Local: TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(row.HourStart, DateTimeKind.Utc), zone)))
            .ToList();

        // Each hour against the mean of the 30 days before it (Today's reference), once it has a day of history.
        // A sliding window over the hours (sorted, one row per hour): [tail, head) holds the 30 days before row.
        int below = 0, compared = 0, head = 0, tail = 0;
        double windowSum = 0;
        foreach (var row in rows)
        {
            while (head < rows.Count && rows[head].HourStart < row.HourStart) windowSum += rows[head++].AirDensity;
            while (tail < head && rows[tail].HourStart < row.HourStart - RiderConditionsEndpoints.ReferenceWindow)
                windowSum -= rows[tail++].AirDensity;
            var count = head - tail;
            if (row.HourStart < fromUtc || count < RiderConditionsEndpoints.ReferenceMinimumHours) continue;
            compared++;
            if (row.AirDensity < windowSum / count) below++;
        }

        var densities = inPeriod.Select(hour => hour.Row.AirDensity).ToList();
        var byHour = inPeriod
            .GroupBy(hour => (Day: hour.Local.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)hour.Local.DayOfWeek, hour.Local.Hour))
            .OrderBy(group => group.Key.Day).ThenBy(group => group.Key.Hour)
            .Select(group => new PublicConditionsHourDTO(group.Key.Day, group.Key.Hour, group.Count(),
                Density(group.Average(hour => hour.Row.AirDensity)), Density(group.Min(hour => hour.Row.AirDensity)),
                Density(group.Max(hour => hour.Row.AirDensity))))
            .ToList();
        var byMonth = inPeriod
            .GroupBy(hour => (hour.Local.Year, hour.Local.Month))
            .OrderBy(group => group.Key.Year).ThenBy(group => group.Key.Month)
            .Select(group => new PublicConditionsMonthDTO(group.Key.Year, group.Key.Month, group.Count(),
                Density(group.Average(hour => hour.Row.AirDensity)), Density(group.Min(hour => hour.Row.AirDensity)),
                Density(group.Max(hour => hour.Row.AirDensity))))
            .ToList();
        var fastest = inPeriod
            .GroupBy(hour => DateOnly.FromDateTime(hour.Local))
            .Where(group => group.Count() >= FastestDayMinimumHours)
            .Select(group => new PublicConditionsDayDTO(group.Key, group.Count(),
                Density(group.Average(hour => hour.Row.AirDensity)), Density(group.Min(hour => hour.Row.AirDensity))))
            .OrderBy(day => day.MeanAirDensity).ThenBy(day => day.Date)
            .Take(FastestDays)
            .ToList();
        // MET supplies the pressure (and outdoors the weather) unless a track sensor covered every hour.
        var met = inPeriod.Any(hour => hour.Row.TemperatureSource != "FacilitySensor");

        return new PublicConditionsProfileDTO(facilityId, timeZone, Utc(fromUtc), Utc(toUtc),
            inPeriod.Count > 0 ? inPeriod[^1].Row.Environment : null,
            inPeriod.Count,
            inPeriod.Any(hour => hour.Row.Estimated),
            densities.Count > 0 ? Density(densities.Average()) : null,
            densities.Count > 0 ? Density(densities.Min()) : null,
            densities.Count > 0 ? Density(densities.Max()) : null,
            compared > 0 ? Math.Round((double)below / compared, 3) : null,
            byHour, byMonth, fastest,
            met ? PublicConditionsAttributionDTO.MetNorway : null);
    }

    /// <summary>Air density to 0.1 g/m³, finer than any source measures.</summary>
    private static double Density(double value) => Math.Round(value, 4);

    private static TimeProvider Clock(HttpContext http) => http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>One hour with a density. A flat class with setters: the module cache serializer stores it.</summary>
    internal sealed class ConditionsRow
    {
        public DateTime HourStart { get; set; }
        public double AirDensity { get; set; }
        public bool Estimated { get; set; }
        public string? TemperatureSource { get; set; }
        public string Environment { get; set; } = "Indoor";
    }
}
