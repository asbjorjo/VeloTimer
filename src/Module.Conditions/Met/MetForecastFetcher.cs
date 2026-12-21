using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Service;
using VeloTime.Module.Conditions.Storage;

namespace VeloTime.Module.Conditions.Met;

/// <summary>
/// One round of MET forecast fetches (docs/atmospheric-conditions-plan.md, "Fetch worker"): every facility that shows
/// conditions and has a location gets a source row; each due source is claimed by one replica with a conditional
/// update, fetched, and stored as the reading for the current hour. Scaling the API never multiplies MET traffic.
/// </summary>
public sealed class MetForecastFetcher(ConditionsDbContext storage, ConditionsFacilities facilities, MetForecastClient met,
    IOptions<MetForecastOptions> options, TimeProvider clock, ILogger<MetForecastFetcher> logger)
{
    private static readonly TimeSpan ClaimFor = TimeSpan.FromMinutes(5);

    /// <summary>Fetches every due facility; returns how many were fetched.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var eligible = (await facilities.GetAsync(cancellationToken))
            .Where(facility => !facility.ConditionsOff && facility.HasLocation)
            .ToDictionary(facility => facility.Id);
        await AddMissingSourcesAsync(eligible.Keys, now, cancellationToken);
        var ids = eligible.Keys.ToList();
        var sources = await storage.Sources.AsNoTracking()
            .Where(source => source.Kind == ConditionsSourceKind.MetForecast && ids.Contains(source.FacilityId))
            .ToListAsync(cancellationToken);
        await DueNowWhenMovedAsync(sources, eligible, now, cancellationToken);
        var due = sources.Where(source => source.NextFetchAt <= now).OrderBy(source => source.NextFetchAt).ToList();
        var fetched = 0;
        foreach (var source in due)
        {
            if (!await ClaimAsync(source.Id, now, cancellationToken)) continue;
            try
            {
                await FetchAsync(source.Id, eligible[source.FacilityId], cancellationToken);
                fetched++;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // One facility's failure (a database error, say) must not end the round for the others.
                logger.LogError(exception, "Conditions fetch for facility {FacilityId} failed.", source.FacilityId);
                storage.ChangeTracker.Clear();
                await ReleaseAfterFailureAsync(source.Id, exception.Message, cancellationToken);
            }
        }
        return fetched;
    }

    /// <summary>
    /// A facility whose pin or elevation changed is a new MET request, so it is fetched now rather than at the old
    /// request's next time: until then Today would show the new elevation against a mean worked out for the old one.
    /// </summary>
    private async Task DueNowWhenMovedAsync(List<ConditionsSource> sources, IReadOnlyDictionary<Guid, ConditionsFacility> eligible,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Right after a fetch, a replica whose cached settings are older than the fetcher's would see the new query as a
        // change and fetch the old one again; a change is only acted on once every replica's cache has caught up.
        var settled = now - 2 * ConditionsFacilities.CacheFor;
        var moved = sources.Where(source => source.NextFetchAt > now && source.LastQuery is not null
                && (source.LastFetchedAt is null || source.LastFetchedAt < settled)
                && !string.Equals(source.LastQuery, Query(eligible[source.FacilityId]), StringComparison.Ordinal))
            .ToList();
        if (moved.Count == 0) return;
        var movedIds = moved.Select(source => source.Id).ToList();
        await storage.Sources.Where(source => movedIds.Contains(source.Id) && source.NextFetchAt > now)
            .ExecuteUpdateAsync(update => update.SetProperty(source => source.NextFetchAt, now), cancellationToken);
        foreach (var source in moved) source.NextFetchAt = now;
    }

    private static string Query(ConditionsFacility facility) =>
        MetForecastClient.Query(facility.Latitude!.Value, facility.Longitude!.Value, facility.Elevation);

    private async Task AddMissingSourcesAsync(IReadOnlyCollection<Guid> facilityIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ids = facilityIds.ToList();
        var existing = await storage.Sources.AsNoTracking()
            .Where(source => source.Kind == ConditionsSourceKind.MetForecast && ids.Contains(source.FacilityId))
            .Select(source => source.FacilityId).ToListAsync(cancellationToken);
        var missing = ids.Except(existing).ToList();
        if (missing.Count == 0) return;
        foreach (var facilityId in missing)
            storage.Sources.Add(new ConditionsSource
            {
                Id = Guid.CreateVersion7(),
                FacilityId = facilityId,
                Kind = ConditionsSourceKind.MetForecast,
                // A new facility is fetched soon, but not by every new facility at the same second.
                NextFetchAt = now + Jitter(TimeSpan.FromMinutes(2)),
            });
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another replica added them first.
            logger.LogDebug("Conditions sources were added concurrently.");
        }
        finally
        {
            storage.ChangeTracker.Clear();
        }
    }

    /// <summary>Takes the source for this replica unless another holds it or fetched it meanwhile.</summary>
    private async Task<bool> ClaimAsync(Guid sourceId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await storage.Sources
            .Where(source => source.Id == sourceId && source.NextFetchAt <= now
                && (source.ClaimedUntil == null || source.ClaimedUntil < now))
            .ExecuteUpdateAsync(update => update.SetProperty(source => source.ClaimedUntil, now + ClaimFor), cancellationToken) == 1;

    /// <summary>Frees the claim and waits <see cref="MetForecastOptions.RetryAfterFailure"/> before the next try.</summary>
    private async Task ReleaseAfterFailureAsync(Guid sourceId, string error, CancellationToken cancellationToken)
    {
        var retryAt = clock.GetUtcNow() + options.Value.RetryAfterFailure;
        var message = error.Length > 500 ? error[..500] : error;
        try
        {
            await storage.Sources.Where(source => source.Id == sourceId).ExecuteUpdateAsync(update => update
                .SetProperty(source => source.ClaimedUntil, (DateTimeOffset?)null)
                .SetProperty(source => source.NextFetchAt, retryAt)
                .SetProperty(source => source.LastError, message), cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The claim then simply runs out.
            logger.LogWarning(exception, "Could not release the conditions source {SourceId}.", sourceId);
        }
    }

    private async Task FetchAsync(Guid sourceId, ConditionsFacility facility, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var source = await storage.Sources.SingleAsync(candidate => candidate.Id == sourceId, cancellationToken);
        var query = Query(facility);
        // A moved pin or a new elevation is a new request: the old Last-Modified says nothing about it.
        var sameRequest = string.Equals(source.LastQuery, query, StringComparison.Ordinal);
        var now = clock.GetUtcNow();
        var result = await met.FetchAsync(query, sameRequest ? source.LastModified : null, now, cancellationToken);
        now = clock.GetUtcNow();
        switch (result)
        {
            case MetForecastResult.Updated updated:
                if (!sameRequest && source.LastQuery is not null)
                    await RecomputePressureAsync(source, facility, cancellationToken);
                await StoreAsync(source, facility, updated.Hours, now, cancellationToken);
                source.LastModified = updated.LastModified;
                source.LastQuery = query;
                source.LastFetchedAt = now;
                source.LastError = null;
                source.NextFetchAt = Next(now, updated.Expires, settings);
                ConditionsInstrumentation.Fetches.Add(1, new KeyValuePair<string, object?>("result", "updated"));
                break;
            case MetForecastResult.NotModified notModified:
                source.LastFetchedAt = now;
                source.LastError = null;
                source.NextFetchAt = Next(now, notModified.Expires, settings);
                // The stored timesteps still hold: the current hour's and the ones ahead were stored with the last 200.
                await TouchAsync(source, now, cancellationToken);
                ConditionsInstrumentation.Fetches.Add(1, new KeyValuePair<string, object?>("result", "not_modified"));
                break;
            case MetForecastResult.Failed failed:
                source.LastError = failed.Error.Length > 500 ? failed.Error[..500] : failed.Error;
                source.NextFetchAt = now + (failed.RetryAfter is { } retry && retry > settings.RetryAfterFailure ? retry : settings.RetryAfterFailure);
                logger.LogWarning("MET forecast for facility {FacilityId} failed: {Error}", facility.Id, failed.Error);
                ConditionsInstrumentation.Fetches.Add(1, new KeyValuePair<string, object?>("result", "failed"));
                break;
        }
        source.ClaimedUntil = null;
        await storage.SaveChangesAsync(cancellationToken);
        storage.ChangeTracker.Clear();
    }

    private async Task StoreAsync(ConditionsSource source, ConditionsFacility facility, IReadOnlyList<MetForecastHour> hours,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        // One read for the stored hours this forecast covers (the current one and up to two days ahead).
        var times = hours.Select(hour => hour.Time).ToList();
        var stored = await storage.Readings
            .Where(candidate => candidate.SourceId == source.Id && times.Contains(candidate.Time))
            .ToDictionaryAsync(candidate => candidate.Time, cancellationToken);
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
            SetPressure(reading, facility.Elevation);
        }
    }

    /// <summary>
    /// The stored station pressure and density follow the elevation they were worked out with. When the request changes
    /// (a new elevation, or a moved pin) the stored hours are worked out again from their sea-level pressure, so the
    /// 30-day mean and later analysis never mix two elevations.
    /// </summary>
    private async Task RecomputePressureAsync(ConditionsSource source, ConditionsFacility facility, CancellationToken cancellationToken)
    {
        var readings = await storage.Readings.Where(reading => reading.SourceId == source.Id).ToListAsync(cancellationToken);
        foreach (var reading in readings)
            SetPressure(reading, facility.Elevation);
    }

    internal static void SetPressure(ConditionsReading reading, double? elevation)
    {
        // The outside air at the facility's elevation; indoor density is worked out when read.
        reading.Pressure = elevation is { } metres && reading is { PressureSeaLevel: { } seaLevel, Temperature: { } temperature }
            ? AirDensity.StationPressure(seaLevel, metres, temperature) : null;
        reading.AirDensity = reading is { Pressure: { } pressure, Temperature: { } kelvin, RelativeHumidity: { } humidity }
            ? AirDensity.Of(pressure, kelvin, humidity) : null;
    }

    /// <summary>
    /// After a 304 the stored forecast still holds, so the readings for this hour and the hours ahead are confirmed as
    /// fresh. Nothing is copied into a new hour: the last 200 stored the hours ahead (<see cref="MetForecastClient.HoursAhead"/>),
    /// and a 304 is no evidence about an hour that forecast did not cover.
    /// </summary>
    private async Task TouchAsync(ConditionsSource source, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        await storage.Readings.Where(reading => reading.SourceId == source.Id && reading.Time >= hour)
            .ExecuteUpdateAsync(update => update.SetProperty(reading => reading.FetchedAt, now), cancellationToken);
    }

    private static DateTimeOffset Next(DateTimeOffset now, DateTimeOffset? expires, MetForecastOptions settings)
    {
        var earliest = now + settings.MinimumRefresh;
        return (expires is { } until && until > earliest ? until : earliest) + Jitter(settings.Jitter);
    }

    private static TimeSpan Jitter(TimeSpan maximum) =>
        maximum <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromSeconds(Random.Shared.NextDouble() * maximum.TotalSeconds);
}
