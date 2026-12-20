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
    /// <summary>
    /// The standard atmosphere's temperature fall with height (K/m). A station can sit hundreds of metres above or below
    /// the track, so its temperature is moved to the track's elevation, as MET's <c>altitude</c> does for forecasts.
    /// </summary>
    public const double LapseRate = 0.0065;
    private const int ReworkPage = 5000;

    /// <summary>Frost is configured: switched on and given a client id.</summary>
    public static bool Configured(FrostOptions settings) => settings.Enabled && !string.IsNullOrWhiteSpace(settings.ClientId);

    public bool Available(ConditionsFacility facility) => Configured(options.Value) && facility.HasLocation && !facility.ConditionsOff;

    /// <summary>
    /// Fetches observations for the facility from the start of <paramref name="from"/>'s hour onwards, at the next round.
    /// Hours already stored are fetched again and replaced. False while a replica is fetching the source: its progress
    /// would overwrite the new start, so the admin tries again in a moment.
    /// </summary>
    public async Task<bool> StartAsync(ConditionsFacility facility, DateTimeOffset from, CancellationToken cancellationToken)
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
            try
            {
                await storage.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException)
            {
                // Another request added the source a moment ago; start that one instead.
                storage.ChangeTracker.Clear();
                return await StartAsync(facility, from, cancellationToken);
            }
            finally
            {
                storage.ChangeTracker.Clear();
            }
        }
        // Only a source nobody holds is restarted, in one conditional update.
        var started = await storage.Sources
            .Where(candidate => candidate.Id == source.Id && (candidate.ClaimedUntil == null || candidate.ClaimedUntil < now))
            .ExecuteUpdateAsync(update => update
                .SetProperty(candidate => candidate.Cursor, start)
                .SetProperty(candidate => candidate.NextFetchAt, now)
                .SetProperty(candidate => candidate.LastError, (string?)null), cancellationToken) == 1;
        storage.ChangeTracker.Clear();
        return started;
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
            var previous = source.Station;
            if (!await PickStationAsync(source, facility, cancellationToken))
                return await FinishAsync(source, fetched: false, cancellationToken);
            if (previous is not null && previous != source.Station)
                await ForgetPreviousStationAsync(source, cancellationToken);
            await Task.Delay(settings.RequestSpacing, clock, cancellationToken);
        }
        else if (source.LastQuery != query)
        {
            await ReworkElevationAsync(source, facility, Elevation(source.LastQuery), cancellationToken);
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
            if (result is FrostResult<FrostObservations>.Failed failed)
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
            IReadOnlyList<FrostHour> hours = [];
            if (result is FrostResult<FrostObservations>.NoData noData)
            {
                // A gap in the station's record, or a query Frost rejected: the reason tells them apart.
                logger.LogInformation("Frost has no observations from {Station} for {From:u} to {To:u}: {Reason}",
                    source.Station, start, end, noData.Reason);
            }
            else
            {
                var observations = ((FrostResult<FrostObservations>.Ok)result).Value;
                hours = observations.Hours;
                if (observations.Series > 0 && hours.Count == 0)
                    logger.LogWarning("Frost sent {Series} series from {Station} for {From:u} to {To:u} but no hour with temperature, humidity and pressure.",
                        observations.Series, source.Station, start, end);
            }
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
        // A backfill that reached now without one complete hour is not a success, whatever each request said.
        if (cursor >= current && !await storage.Readings.AnyAsync(reading => reading.SourceId == source.Id, cancellationToken))
            source.LastError = $"MET Norway has no complete hourly observations (temperature, humidity and air pressure) from {source.Station} in this period.";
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
        var candidates = result is FrostResult<IReadOnlyList<FrostStation>>.Ok found
            ? found.Value.Where(candidate => candidate.Distance <= settings.MaximumStationDistance).ToList()
            : [];
        FrostStation? station = null;
        if (candidates.Count > 0)
        {
            // Pressure alone is not enough: a reading needs hourly temperature and humidity from the same station.
            await Task.Delay(settings.RequestSpacing, clock, cancellationToken);
            var available = await frost.CompleteStationsAsync(candidates.Select(candidate => candidate.Id).ToList(), now, cancellationToken);
            if (available is FrostResult<IReadOnlySet<string>>.Failed unavailable)
            {
                source.LastError = Trim(unavailable.Error);
                source.NextFetchAt = now + (unavailable.RetryAfter is { } wait && wait > settings.RetryAfterFailure ? wait : settings.RetryAfterFailure);
                return false;
            }
            var complete = available is FrostResult<IReadOnlySet<string>>.Ok ok ? ok.Value : new HashSet<string>();
            station = candidates.FirstOrDefault(candidate => complete.Contains(candidate.Id));
        }
        if (station is null)
        {
            source.LastError = string.Create(CultureInfo.InvariantCulture,
                $"No MET Norway weather station within {settings.MaximumStationDistance / 1000:0} km observes hourly temperature, humidity and air pressure.");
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
        var lift = source.StationElevation is { } station && facility.Elevation is { } track ? LapseRate * (station - track) : 0;
        var stored = await storage.Readings.Where(reading => reading.SourceId == source.Id && reading.Time >= first && reading.Time <= last)
            .ToDictionaryAsync(reading => reading.Time, cancellationToken);
        foreach (var hour in hours)
        {
            if (!stored.TryGetValue(hour.Time, out var reading))
            {
                reading = new ConditionsReading { SourceId = source.Id, FacilityId = facility.Id, Time = hour.Time };
                storage.Readings.Add(reading);
            }
            reading.Temperature = hour.Temperature + lift;
            reading.RelativeHumidity = hour.RelativeHumidity;
            reading.PressureSeaLevel = hour.PressureSeaLevel;
            reading.WindSpeed = hour.WindSpeed;
            reading.WindFromDirection = hour.WindFromDirection;
            reading.FetchedAt = now;
            MetForecastFetcher.SetPressure(reading, facility.Elevation);
        }
    }

    /// <summary>
    /// A moved pin chose another station: its readings would mix two places under one source, so they go, and the
    /// backfill starts again from the first hour that was stored.
    /// </summary>
    private async Task ForgetPreviousStationAsync(ConditionsSource source, CancellationToken cancellationToken)
    {
        var first = await storage.Readings.Where(reading => reading.SourceId == source.Id)
            .MinAsync(reading => (DateTimeOffset?)reading.Time, cancellationToken);
        await storage.Readings.Where(reading => reading.SourceId == source.Id).ExecuteDeleteAsync(cancellationToken);
        if (first is { } start && (source.Cursor is null || start < source.Cursor)) source.Cursor = start;
    }

    /// <summary>
    /// A new elevation: each stored hour's temperature moves by the lapse rate and its pressure and density are worked
    /// out again, a page at a time so a long backfill is never held in memory at once.
    /// </summary>
    private async Task ReworkElevationAsync(ConditionsSource source, ConditionsFacility facility, double? previous, CancellationToken cancellationToken)
    {
        var shift = previous is { } old && facility.Elevation is { } now && source.StationElevation is not null
            ? LapseRate * (old - now) : 0;
        DateTimeOffset? after = null;
        while (true)
        {
            var page = await storage.Readings.Where(reading => reading.SourceId == source.Id && (after == null || reading.Time > after))
                .OrderBy(reading => reading.Time).Take(ReworkPage).ToListAsync(cancellationToken);
            if (page.Count == 0) break;
            foreach (var reading in page)
            {
                reading.Temperature += shift;
                MetForecastFetcher.SetPressure(reading, facility.Elevation);
            }
            await storage.SaveChangesAsync(cancellationToken);
            foreach (var reading in page) storage.Entry(reading).State = EntityState.Detached;
            after = page[^1].Time;
        }
    }

    private static double? Elevation(string query) =>
        query.Split("&altitude=") is [_, var metres] && double.TryParse(metres, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value : null;

    /// <summary>The coordinates part of a forecast query; a new elevation alone keeps the station.</summary>
    private static string Place(string query) => query.Split("&altitude=")[0];

    private static DateTimeOffset Hour(DateTimeOffset time)
    {
        var utc = time.UtcDateTime;
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    private static string Trim(string error) => error.Length > 500 ? error[..500] : error;
}
