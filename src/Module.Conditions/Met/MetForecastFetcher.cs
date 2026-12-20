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
        var due = await storage.Sources.AsNoTracking()
            .Where(source => source.Kind == ConditionsSourceKind.MetForecast && ids.Contains(source.FacilityId) && source.NextFetchAt <= now)
            .OrderBy(source => source.NextFetchAt)
            .ToListAsync(cancellationToken);
        var fetched = 0;
        foreach (var source in due)
        {
            if (!await ClaimAsync(source.Id, now, cancellationToken)) continue;
            await FetchAsync(source.Id, eligible[source.FacilityId], cancellationToken);
            fetched++;
        }
        return fetched;
    }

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

    private async Task FetchAsync(Guid sourceId, ConditionsFacility facility, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var source = await storage.Sources.SingleAsync(candidate => candidate.Id == sourceId, cancellationToken);
        var query = MetForecastClient.Query(facility.Latitude!.Value, facility.Longitude!.Value, facility.Elevation);
        // A moved pin or a new elevation is a new request: the old Last-Modified says nothing about it.
        var sameRequest = string.Equals(source.LastQuery, query, StringComparison.Ordinal);
        var now = clock.GetUtcNow();
        var result = await met.FetchAsync(query, sameRequest ? source.LastModified : null, now, cancellationToken);
        now = clock.GetUtcNow();
        switch (result)
        {
            case MetForecastResult.Updated updated:
                await StoreAsync(source, facility, updated.Hour, now, cancellationToken);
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
                // The stored reading still holds; keep it current for this hour.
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

    private async Task StoreAsync(ConditionsSource source, ConditionsFacility facility, MetForecastHour hour, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var reading = await storage.Readings.SingleOrDefaultAsync(
            candidate => candidate.SourceId == source.Id && candidate.Time == hour.Time, cancellationToken);
        if (reading is null)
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
        // The outside air at the facility's elevation; indoor density is worked out when read.
        reading.Pressure = facility.Elevation is { } elevation
            ? AirDensity.StationPressure(hour.PressureSeaLevel, elevation, hour.Temperature) : null;
        reading.AirDensity = reading.Pressure is { } pressure ? AirDensity.Of(pressure, hour.Temperature, hour.RelativeHumidity) : null;
    }

    /// <summary>
    /// After a 304 the newest stored reading still describes now; when the hour has turned it is carried into this hour,
    /// so history stays hourly.
    /// </summary>
    private async Task TouchAsync(ConditionsSource source, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var latest = await storage.Readings.Where(reading => reading.SourceId == source.Id)
            .OrderByDescending(reading => reading.Time).FirstOrDefaultAsync(cancellationToken);
        if (latest is null) return;
        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        if (latest.Time >= hour)
        {
            latest.FetchedAt = now;
            return;
        }
        storage.Readings.Add(new ConditionsReading
        {
            SourceId = latest.SourceId, FacilityId = latest.FacilityId, Time = hour,
            Temperature = latest.Temperature, RelativeHumidity = latest.RelativeHumidity, PressureSeaLevel = latest.PressureSeaLevel,
            Pressure = latest.Pressure, AirDensity = latest.AirDensity, WindSpeed = latest.WindSpeed,
            WindFromDirection = latest.WindFromDirection, FetchedAt = now,
        });
    }

    private static DateTimeOffset Next(DateTimeOffset now, DateTimeOffset? expires, MetForecastOptions settings)
    {
        var earliest = now + settings.MinimumRefresh;
        return (expires is { } until && until > earliest ? until : earliest) + Jitter(settings.Jitter);
    }

    private static TimeSpan Jitter(TimeSpan maximum) =>
        maximum <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromSeconds(Random.Shared.NextDouble() * maximum.TotalSeconds);
}
