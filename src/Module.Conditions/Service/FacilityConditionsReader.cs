using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Service;

/// <summary>Current conditions for facilities, from the stored MET readings and the facilities' settings.</summary>
public sealed class FacilityConditionsReader(ConditionsDbContext storage, ConditionsFacilities facilities, TimeProvider clock)
{
    /// <summary>The conditions now at each facility that shows them and has a recent reading; others are left out.</summary>
    public async Task<IReadOnlyList<FacilityConditionsDTO>> CurrentAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var settings = (await facilities.GetAsync(cancellationToken))
            .Where(facility => facilityIds.Contains(facility.Id) && !facility.ConditionsOff)
            .ToDictionary(facility => facility.Id);
        if (settings.Count == 0) return [];
        var ids = settings.Keys.ToList();
        var forecasts = storage.Readings.AsNoTracking().Where(reading => ids.Contains(reading.FacilityId)
            && storage.Sources.Any(source => source.Id == reading.SourceId && source.Kind == ConditionsSourceKind.MetForecast));

        // The hour now: the newest timestep at or before now, or the first one within the hour ahead (a new facility
        // fetched just before the hour turns). Hours further ahead are stored for later, not shown.
        var soon = now.AddHours(1);
        var candidates = await forecasts.Where(reading => reading.Time > now.AddHours(-EffectiveConditions.MaximumAge.TotalHours - 1)
                && reading.Time <= soon)
            .ToListAsync(cancellationToken);
        var latest = candidates.GroupBy(reading => reading.FacilityId).ToDictionary(group => group.Key,
            group => group.Where(reading => reading.Time <= now).MaxBy(reading => reading.Time) ?? group.MinBy(reading => reading.Time)!);
        if (latest.Count == 0) return [];

        // The 30-day mean is summed in the database, not read row by row (about 720 rows a facility).
        var from = now - EffectiveConditions.MeanWindow;
        var withLatest = latest.Keys.ToList();
        var means = await forecasts.Where(reading => withLatest.Contains(reading.FacilityId) && reading.Time >= from
                && reading.Time <= now && reading.Pressure != null)
            .GroupBy(reading => reading.FacilityId)
            .Select(group => new ConditionsWindow
            {
                FacilityId = group.Key,
                Count = group.Count(),
                MeanPressure = group.Average(reading => reading.Pressure!.Value),
                MeanOutdoorDensity = group.Average(reading => reading.AirDensity),
            })
            .ToDictionaryAsync(window => window.FacilityId, cancellationToken);

        var result = new List<FacilityConditionsDTO>();
        foreach (var (facilityId, reading) in latest)
        {
            if (EffectiveConditions.Compute(settings[facilityId], reading, means.GetValueOrDefault(facilityId), now) is { } conditions)
                result.Add(conditions);
        }
        return result;
    }

    /// <summary>
    /// The effective conditions of every hour in [<paramref name="from"/>, <paramref name="to"/>) that has started, for
    /// every facility that shows conditions, ordered by facility and hour. Hours ahead are forecasts that later fetches
    /// overwrite, so they are left out until they begin.
    /// </summary>
    public async Task<IReadOnlyList<FacilityConditionsHourDTO>> HoursAsync(DateTimeOffset from, DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (to > now) to = now;
        if (from >= to) return [];
        var settings = (await facilities.GetAsync(cancellationToken)).Where(facility => !facility.ConditionsOff)
            .ToDictionary(facility => facility.Id);
        if (settings.Count == 0) return [];
        var ids = settings.Keys.ToList();
        // A forecast counts for an hour only when it was fetched or confirmed at most MaximumAge before the hour began,
        // as for the conditions now: during a fetch outage the hours stored ahead stay in, older guesses do not.
        var maximumAge = EffectiveConditions.MaximumAge.TotalHours;
        var readings = await storage.Readings.AsNoTracking()
            .Where(reading => ids.Contains(reading.FacilityId) && reading.Time >= from && reading.Time < to
                && reading.FetchedAt >= reading.Time.AddHours(-maximumAge)
                && storage.Sources.Any(source => source.Id == reading.SourceId && source.Kind == ConditionsSourceKind.MetForecast))
            .OrderBy(reading => reading.FacilityId).ThenBy(reading => reading.Time)
            .ToListAsync(cancellationToken);
        return readings.Select(reading => EffectiveConditions.Hour(settings[reading.FacilityId], reading)).ToList();
    }
}

/// <summary>A facility's stored readings of the last 30 days, summed: station pressure and the outdoor density.</summary>
public sealed class ConditionsWindow
{
    public Guid FacilityId { get; set; }
    public int Count { get; set; }
    public double MeanPressure { get; set; }
    public double? MeanOutdoorDensity { get; set; }
}
