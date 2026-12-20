using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Met;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Service;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Frost;

/// <summary>
/// Station observations from MET Norway's Frost (docs/atmospheric-conditions-plan.md, "Backfill"). A facility admin
/// starts a backfill from a date (<see cref="StartAsync"/>); each round then fetches the due sources a month at a time
/// up to now, and afterwards keeps following with the last day fetched again every few hours. Sources are claimed like
/// forecasts, so replicas never fetch the same source twice.
/// </summary>
public sealed class FrostFetcher(ConditionsDbContext storage, ConditionsFacilities facilities, FrostClient frost,
    IOptions<FrostOptions> options, TimeProvider clock, ILogger<FrostFetcher> logger)
{
    private static readonly TimeSpan ClaimFor = TimeSpan.FromMinutes(15);

    /// <summary>Frost is configured: switched on and given a client id.</summary>
    public static bool Configured(FrostOptions settings) => settings.Enabled && !string.IsNullOrWhiteSpace(settings.ClientId);

    public bool Available(ConditionsFacility facility) => Configured(options.Value) && facility.HasLocation && !facility.ConditionsOff;

    /// <summary>
    /// Fetches observations for the facility from the start of <paramref name="from"/>'s hour onwards, at the next round.
    /// Hours already stored are fetched again and replaced.
    /// </summary>
    public async Task StartAsync(ConditionsFacility facility, DateTimeOffset from, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var start = Hour(from);
        var source = await storage.Sources.SingleOrDefaultAsync(
            candidate => candidate.FacilityId == facility.Id && candidate.Kind == ConditionsSourceKind.MetObservation, cancellationToken);
        if (source is null)
        {
            storage.Sources.Add(new ConditionsSource
            {
                Id = Guid.CreateVersion7(),
                FacilityId = facility.Id,
                Kind = ConditionsSourceKind.MetObservation,
                NextFetchAt = now,
                Cursor = start,
            });
        }
        else
        {
            source.Cursor = start;
            source.NextFetchAt = now;
            source.LastError = null;
        }
        await storage.SaveChangesAsync(cancellationToken);
        storage.ChangeTracker.Clear();
    }

    /// <summary>Fetches every due observation source; returns how many were fetched.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var eligible = (await facilities.GetAsync(cancellationToken))
            .Where(facility => !facility.ConditionsOff && facility.HasLocation)
            .ToDictionary(facility => facility.Id);
        var ids = eligible.Keys.ToList();
        var due = await storage.Sources.AsNoTracking()
            .Where(source => source.Kind == ConditionsSourceKind.MetObservation && source.Cursor != null
                && source.NextFetchAt <= now && ids.Contains(source.FacilityId))
            .OrderBy(source => source.NextFetchAt)
            .Select(source => new { source.Id, source.FacilityId })
            .ToListAsync(cancellationToken);
        var fetched = 0;
        foreach (var source in due)
        {
            if (!await ClaimAsync(source.Id, now, cancellationToken)) continue;
            try
            {
                if (await FetchAsync(source.Id, eligible[source.FacilityId], cancellationToken)) fetched++;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Observations for facility {FacilityId} failed.", source.FacilityId);
                storage.ChangeTracker.Clear();
                await ReleaseAsync(source.Id, exception.Message, cancellationToken);
            }
        }
        return fetched;
    }

    private async Task<bool> ClaimAsync(Guid sourceId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await storage.Sources
            .Where(source => source.Id == sourceId && source.NextFetchAt <= now
                && (source.ClaimedUntil == null || source.ClaimedUntil < now))
            .ExecuteUpdateAsync(update => update.SetProperty(source => source.ClaimedUntil, now + ClaimFor), cancellationToken) == 1;

    private async Task ReleaseAsync(Guid sourceId, string error, CancellationToken cancellationToken)
    {
        var retryAt = clock.GetUtcNow() + options.Value.RetryAfterFailure;
        var message = Trim(error);
        try
        {
            await storage.Sources.Where(source => source.Id == sourceId).ExecuteUpdateAsync(update => update
                .SetProperty(source => source.ClaimedUntil, (DateTimeOffset?)null)
                .SetProperty(source => source.NextFetchAt, retryAt)
                .SetProperty(source => source.LastError, message), cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not release the conditions source {SourceId}.", sourceId);
        }
    }

    /// <summary>One source's turn: pick the station when needed, then fetch up to <see cref="FrostOptions.ChunksPerRound"/> chunks.</summary>
    private async Task<bool> FetchAsync(Guid sourceId, ConditionsFacility facility, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var source = await storage.Sources.SingleAsync(candidate => candidate.Id == sourceId, cancellationToken);
        var query = MetForecastClient.Query(facility.Latitude!.Value, facility.Longitude!.Value, facility.Elevation);
        var place = Place(query);
        if (source.Station is null || source.LastQuery is null || Place(source.LastQuery) != place)
        {
            if (!await PickStationAsync(source, facility, cancellationToken))
                return await FinishAsync(source, fetched: false, cancellationToken);
            await Task.Delay(settings.RequestSpacing, clock, cancellationToken);
        }
        if (source.LastQuery is not null && source.LastQuery != query)
        {
            // A new elevation: the stored hours' pressure at the track is worked out again, as for forecasts.
            foreach (var reading in await storage.Readings.Where(reading => reading.SourceId == source.Id).ToListAsync(cancellationToken))
                MetForecastFetcher.SetPressure(reading, facility.Elevation);
        }
        source.LastQuery = query;

        var now = clock.GetUtcNow();
        var current = Hour(now);
        var cursor = source.Cursor!.Value;
        // Following: the last day is fetched again, since stations report late and quality control corrects values.
        var start = cursor > current - settings.Overlap ? cursor - settings.Overlap : cursor;
        var fetched = false;
        for (var chunk = 0; chunk < settings.ChunksPerRound && start < current; chunk++)
        {
            if (chunk > 0) await Task.Delay(settings.RequestSpacing, clock, cancellationToken);
            var end = start + settings.Chunk < current ? start + settings.Chunk : current;
            var result = await frost.ObservationsAsync(source.Station!, start, end, clock.GetUtcNow(), cancellationToken);
            if (result is FrostResult<IReadOnlyList<FrostHour>>.Failed failed)
            {
                source.LastError = Trim(failed.Error);
                source.NextFetchAt = clock.GetUtcNow() + (failed.RetryAfter is { } retry && retry > settings.RetryAfterFailure ? retry : settings.RetryAfterFailure);
                source.ClaimedUntil = null;
                logger.LogWarning("Frost observations for facility {FacilityId} failed: {Error}", facility.Id, failed.Error);
                ConditionsInstrumentation.ObservationFetches.Add(1, new KeyValuePair<string, object?>("result", "failed"));
                await storage.SaveChangesAsync(cancellationToken);
                storage.ChangeTracker.Clear();
                return fetched;
            }
            var hours = ((FrostResult<IReadOnlyList<FrostHour>>.Ok)result).Value;
            await StoreAsync(source, facility, hours, clock.GetUtcNow(), cancellationToken);
            ConditionsInstrumentation.ObservationFetches.Add(1, new KeyValuePair<string, object?>("result", hours.Count > 0 ? "stored" : "empty"));
            if (end > cursor) source.Cursor = cursor = end;
            source.LastFetchedAt = clock.GetUtcNow();
            source.LastError = null;
            fetched = true;
            // Progress survives a crash in a long backfill.
            await storage.SaveChangesAsync(cancellationToken);
            start = end;
        }
        source.NextFetchAt = cursor >= current ? clock.GetUtcNow() + settings.FollowInterval : clock.GetUtcNow();
        return await FinishAsync(source, fetched, cancellationToken);
    }

    private async Task<bool> FinishAsync(ConditionsSource source, bool fetched, CancellationToken cancellationToken)
    {
        source.ClaimedUntil = null;
        await storage.SaveChangesAsync(cancellationToken);
        storage.ChangeTracker.Clear();
        return fetched;
    }

    /// <summary>Takes the nearest station with sea-level pressure within reach; false (with the reason stored) when none is.</summary>
    private async Task<bool> PickStationAsync(ConditionsSource source, ConditionsFacility facility, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var result = await frost.StationsAsync(facility.Latitude!.Value, facility.Longitude!.Value, now, cancellationToken);
        if (result is FrostResult<IReadOnlyList<FrostStation>>.Failed failed)
        {
            source.LastError = Trim(failed.Error);
            source.NextFetchAt = now + (failed.RetryAfter is { } retry && retry > settings.RetryAfterFailure ? retry : settings.RetryAfterFailure);
            return false;
        }
        var station = ((FrostResult<IReadOnlyList<FrostStation>>.Ok)result).Value
            .FirstOrDefault(candidate => candidate.Distance <= settings.MaximumStationDistance);
        if (station is null)
        {
            source.LastError = string.Create(CultureInfo.InvariantCulture,
                $"No MET Norway weather station with air pressure within {settings.MaximumStationDistance / 1000:0} km.");
            // Stations rarely open; look again tomorrow, or as soon as an admin starts again.
            source.NextFetchAt = now + TimeSpan.FromDays(1);
            return false;
        }
        source.Station = station.Id;
        source.StationName = station.Name is { Length: > 200 } name ? name[..200] : station.Name;
        source.StationDistance = station.Distance;
        source.StationElevation = station.Elevation;
        return true;
    }

    private async Task StoreAsync(ConditionsSource source, ConditionsFacility facility, IReadOnlyList<FrostHour> hours, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (hours.Count == 0) return;
        var first = hours[0].Time;
        var last = hours[^1].Time;
        var stored = await storage.Readings.Where(reading => reading.SourceId == source.Id && reading.Time >= first && reading.Time <= last)
            .ToDictionaryAsync(reading => reading.Time, cancellationToken);
        foreach (var hour in hours)
        {
            if (!stored.TryGetValue(hour.Time, out var reading))
            {
                reading = new ConditionsReading { SourceId = source.Id, FacilityId = facility.Id, Time = hour.Time };
                storage.Readings.Add(reading);
            }
            reading.Temperature = hour.Temperature;
            reading.RelativeHumidity = hour.RelativeHumidity;
            reading.PressureSeaLevel = hour.PressureSeaLevel;
            reading.WindSpeed = hour.WindSpeed;
            reading.WindFromDirection = hour.WindFromDirection;
            reading.FetchedAt = now;
            MetForecastFetcher.SetPressure(reading, facility.Elevation);
        }
    }

    /// <summary>The coordinates part of a forecast query; a new elevation alone keeps the station.</summary>
    private static string Place(string query) => query.Split("&altitude=")[0];

    private static DateTimeOffset Hour(DateTimeOffset time)
    {
        var utc = time.UtcDateTime;
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    private static string Trim(string error) => error.Length > 500 ? error[..500] : error;
}
