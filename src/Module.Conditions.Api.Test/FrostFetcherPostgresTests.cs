using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Frost;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Met;
using VeloTime.Module.Conditions.Model;
using VeloTime.Module.Conditions.Service;
using VeloTime.Module.Facilities.Client;

namespace VeloTime.Module.Conditions.Api.Test;

/// <summary>Observation backfill against PostgreSQL: station choice, monthly chunks, following, and observations winning in history.</summary>
public sealed class FrostFetcherPostgresTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly Guid Outdoor = Guid.Parse("f0570000-0000-4000-8000-0000000000a1");

    private readonly MutableClock clock = new(new DateTimeOffset(2026, 12, 20, 14, 35, 0, TimeSpan.Zero));
    private readonly List<string> requests = [];
    private string stations = FrostTests.StationsSample;
    private string available = FrostTests.AvailableSample;
    private string observations = FrostTests.ObservationsSample;
    private Func<string, HttpResponseMessage?> answer = _ => null;
    private double maximumDistance = 50_000;
    private double latitude = 58.89999;
    private double elevation = 40;

    [PostgresFact]
    public async Task Backfill_picks_the_nearest_station_fetches_a_month_at_a_time_and_then_follows()
    {
        await database.ResetAsync();
        await StartAsync(clock.Now.AddDays(-70));
        Assert.Equal(1, await RunAsync());

        // Nearby stations, which of them observe all three hourly, then 31 + 31 + 8 days of observations.
        Assert.StartsWith("/sources/v0.jsonld", requests[0]);
        Assert.StartsWith("/observations/availableTimeSeries/v0.jsonld?sources=SN44560", requests[1]);
        Assert.Equal(3, requests.Count(request => request.StartsWith("/observations/v0.jsonld", StringComparison.Ordinal)));
        await using (var context = database.CreateContext())
        {
            var source = await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.Kind == ConditionsSourceKind.MetObservation);
            Assert.Equal("SN44560", source.Station);
            Assert.Equal("SOLA", source.StationName);
            Assert.Equal(6250, source.StationDistance);
            Assert.Equal(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero), source.Cursor);
            Assert.Null(source.LastError);
            Assert.Null(source.ClaimedUntil);
            Assert.Equal(clock.Now.AddHours(6), source.NextFetchAt);
            var readings = await context.Readings.AsNoTracking().Where(reading => reading.SourceId == source.Id).ToListAsync();
            Assert.Equal(2, readings.Count);
            Assert.All(readings, reading => Assert.Equal(AirDensity.StationPressure(reading.PressureSeaLevel!.Value, 40, reading.Temperature!.Value),
                reading.Pressure!.Value, 6));
            // Sola's 7 m against the track's 40 m: the station's air is moved 33 m up.
            Assert.Equal(6.5 + AirDensity.ZeroCelsius - FrostFetcher.LapseRate * 33,
                readings.OrderBy(reading => reading.Time).First().Temperature!.Value, 6);
        }

        // Nothing is due until the follow-up, which fetches the last day again.
        requests.Clear();
        Assert.Equal(0, await RunAsync());
        clock.Now = clock.Now.AddHours(6);
        Assert.Equal(1, await RunAsync());
        var follow = Assert.Single(requests);
        Assert.Contains("referencetime=2026-12-19T14%3A00%3A00Z%2F2026-12-20T20%3A00%3A00Z", follow);
    }

    [PostgresFact]
    public async Task No_station_in_reach_is_reported_and_tried_again_tomorrow()
    {
        await database.ResetAsync();
        maximumDistance = 5_000;
        await StartAsync(clock.Now.AddDays(-3));
        Assert.Equal(0, await RunAsync());
        await using var context = database.CreateContext();
        var source = await context.Sources.AsNoTracking().SingleAsync();
        Assert.Null(source.Station);
        Assert.Equal("No MET Norway weather station within 5 km observes hourly temperature, humidity and air pressure.", source.LastError);
        Assert.Equal(clock.Now.AddDays(1), source.NextFetchAt);
        Assert.Single(requests);
    }

    [PostgresFact]
    public async Task A_station_without_every_hourly_series_is_passed_over()
    {
        await database.ResetAsync();
        maximumDistance = 100_000;
        // Sola is not offered by the availability answer; the next station has all three.
        available = FrostTests.AvailableSample.Replace("SN44560", "SN99999").Replace("\"SN44080:0\",\"elementId\":\"relative_humidity\",\"timeResolution\":\"PT1H\",\"timeSeriesId\":0,\"validTo\":\"2010-01-01T00:00:00.000Z\"",
            "\"SN44080:0\",\"elementId\":\"relative_humidity\",\"timeResolution\":\"PT1H\",\"timeSeriesId\":0");
        await StartAsync(clock.Now.AddDays(-3));
        Assert.Equal(1, await RunAsync());
        await using var context = database.CreateContext();
        Assert.Equal("SN44080", (await context.Sources.AsNoTracking().SingleAsync()).Station);
    }

    [PostgresFact]
    public async Task Data_without_a_complete_hour_is_reported_once_caught_up()
    {
        await database.ResetAsync();
        observations = FrostTests.ObservationsSample.Replace("relative_humidity", "dew_point_temperature");
        await StartAsync(clock.Now.AddDays(-3));
        await RunAsync();
        await using var context = database.CreateContext();
        var source = await context.Sources.AsNoTracking().SingleAsync();
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero), source.Cursor);
        Assert.Equal("MET Norway has no complete hourly observations (temperature, humidity and air pressure) from SN44560 in this period.",
            source.LastError);
    }

    [PostgresFact]
    public async Task Refused_and_throttled_requests_keep_the_cursor_and_wait()
    {
        await database.ResetAsync();
        await StartAsync(clock.Now.AddDays(-3));
        answer = path => path.StartsWith("/observations/v0", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null;
        await RunAsync();
        await using (var context = database.CreateContext())
        {
            var source = await context.Sources.AsNoTracking().SingleAsync();
            Assert.Equal("Frost refused the client id.", source.LastError);
            Assert.Equal(clock.Now.AddMinutes(30), source.NextFetchAt);
            Assert.Equal(new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero), source.Cursor);
            Assert.Null(source.ClaimedUntil);
        }

        clock.Now = clock.Now.AddMinutes(30);
        answer = path =>
        {
            if (!path.StartsWith("/observations/v0", StringComparison.Ordinal)) return null;
            var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(2));
            return throttled;
        };
        await RunAsync();
        await using (var context = database.CreateContext())
        {
            var source = await context.Sources.AsNoTracking().SingleAsync();
            Assert.Equal("Frost answered 429.", source.LastError);
            Assert.Equal(clock.Now.AddHours(2), source.NextFetchAt);
        }
    }

    [PostgresFact]
    public async Task A_restart_waits_while_a_replica_holds_the_source()
    {
        await database.ResetAsync();
        await StartAsync(clock.Now.AddDays(-3));
        await using (var context = database.CreateContext())
            await context.Sources.ExecuteUpdateAsync(update => update.SetProperty(source => source.ClaimedUntil, clock.Now.AddMinutes(5)));
        Assert.False(await StartAsync(clock.Now.AddDays(-30), expect: false));
        await using (var context = database.CreateContext())
            Assert.Equal(new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero), (await context.Sources.AsNoTracking().SingleAsync()).Cursor);
    }

    [PostgresFact]
    public async Task A_moved_pin_forgets_the_old_station_and_fetches_again_from_the_start()
    {
        await database.ResetAsync();
        await StartAsync(clock.Now.AddDays(-70));
        await RunAsync();
        stations = FrostTests.StationsSample.Replace("SN44560", "SN11111");
        available = FrostTests.AvailableSample.Replace("SN44560", "SN11111");
        observations = """{"data":[]}""";
        latitude = 59.1;
        clock.Now = clock.Now.AddHours(6);
        requests.Clear();
        await RunAsync();
        await using var context = database.CreateContext();
        var source = await context.Sources.AsNoTracking().SingleAsync();
        Assert.Equal("SN11111", source.Station);
        Assert.Empty(await context.Readings.AsNoTracking().Where(reading => reading.SourceId == source.Id).ToListAsync());
        // The old station's first hour (1 November) is where the new station starts.
        Assert.Contains(requests, request => request.Contains("referencetime=2026-11-01T10%3A00%3A00Z", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task A_new_elevation_moves_stored_temperatures_and_pressure()
    {
        await database.ResetAsync();
        await StartAsync(clock.Now.AddDays(-3));
        await RunAsync();
        double before;
        await using (var context = database.CreateContext())
            before = (await context.Readings.AsNoTracking().OrderBy(reading => reading.Time).FirstAsync()).Temperature!.Value;
        elevation = 140;
        clock.Now = clock.Now.AddHours(6);
        await RunAsync();
        await using (var context = database.CreateContext())
        {
            var reading = await context.Readings.AsNoTracking().OrderBy(candidate => candidate.Time).FirstAsync();
            Assert.Equal(before - FrostFetcher.LapseRate * 100, reading.Temperature!.Value, 6);
            Assert.Equal(AirDensity.StationPressure(reading.PressureSeaLevel!.Value, 140, reading.Temperature!.Value), reading.Pressure!.Value, 6);
        }
    }

    [PostgresFact]
    public async Task History_takes_the_observation_where_there_is_one()
    {
        await database.ResetAsync();
        var hour = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        await using (var context = database.CreateContext())
        {
            var forecast = new ConditionsSource { Id = Guid.CreateVersion7(), FacilityId = Outdoor, Kind = ConditionsSourceKind.MetForecast, NextFetchAt = clock.Now };
            var observed = new ConditionsSource { Id = Guid.CreateVersion7(), FacilityId = Outdoor, Kind = ConditionsSourceKind.MetObservation, NextFetchAt = clock.Now };
            context.Sources.AddRange(forecast, observed);
            context.Readings.AddRange(
                Reading(forecast, hour, 99000), Reading(forecast, hour.AddHours(1), 99100),
                Reading(observed, hour, 100340));
            await context.SaveChangesAsync();
        }
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<FacilityConditionsHistory>();
        var facility = (await history.FacilityAsync(Outdoor, default))!;
        var hours = await history.ReadAsync(facility, ConditionsBucket.Hour, hour.AddHours(-1), hour.AddHours(3), default);
        Assert.Equal([100340, 99100], hours.Points.Select(point => point.PressureSeaLevel).ToArray());
        Assert.Equal([1, 0], hours.Points.Select(point => point.ObservedHours).ToArray());
        var days = await history.ReadAsync(facility, ConditionsBucket.Day, hour.AddDays(-1), hour.AddDays(1), default);
        var day = Assert.Single(days.Points);
        Assert.Equal(2, day.Hours);
        Assert.Equal(1, day.ObservedHours);

        var status = await history.StatusAsync(facility, default);
        Assert.True(status.ObservationsAvailable);
    }

    [PostgresFact]
    public async Task Hours_for_Statistics_take_the_observation_and_keep_it_without_the_forecast_age_limit()
    {
        await database.ResetAsync();
        var hour = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        await using (var context = database.CreateContext())
        {
            var forecast = new ConditionsSource { Id = Guid.CreateVersion7(), FacilityId = Outdoor, Kind = ConditionsSourceKind.MetForecast, NextFetchAt = clock.Now };
            var observed = new ConditionsSource { Id = Guid.CreateVersion7(), FacilityId = Outdoor, Kind = ConditionsSourceKind.MetObservation, NextFetchAt = clock.Now };
            context.Sources.AddRange(forecast, observed);
            var backfilled = Reading(observed, hour.AddHours(2), 100500);
            // Backfilled weeks later: an observation is measured, so the forecast's three-hour limit does not apply.
            backfilled.FetchedAt = clock.Now;
            context.Readings.AddRange(
                Reading(forecast, hour, 99000), Reading(forecast, hour.AddHours(1), 99100),
                Reading(observed, hour, 100340), backfilled);
            await context.SaveChangesAsync();
        }
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var hours = await scope.ServiceProvider.GetRequiredService<FacilityConditionsReader>()
            .HoursAsync(hour.AddHours(-1), hour.AddHours(4), default);
        Assert.Equal([hour, hour.AddHours(1), hour.AddHours(2)], hours.Select(candidate => candidate.Time).ToArray());
        Assert.Equal([ConditionsSourceKind.MetObservation, ConditionsSourceKind.MetForecast, ConditionsSourceKind.MetObservation],
            hours.Select(candidate => candidate.TemperatureSource!.Value).ToArray());
        var station = AirDensity.StationPressure(100340, elevation, 280);
        Assert.Equal(station, hours[0].Pressure!.Value, 6);
    }

    private static ConditionsReading Reading(ConditionsSource source, DateTimeOffset time, double seaLevel) => new()
    {
        SourceId = source.Id,
        FacilityId = source.FacilityId,
        Time = time,
        Temperature = 280,
        RelativeHumidity = 0.8,
        PressureSeaLevel = seaLevel,
        FetchedAt = time,
    };

    private async Task<bool> StartAsync(DateTimeOffset from, bool expect = true)
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<FacilityConditionsHistory>();
        var frost = scope.ServiceProvider.GetRequiredService<FrostFetcher>();
        var facility = (await history.FacilityAsync(Outdoor, default))!;
        Assert.True(frost.Available(facility));
        var started = await frost.StartAsync(facility, from, default);
        Assert.Equal(expect, started);
        return started;
    }

    private async Task<int> RunAsync()
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FrostFetcher>().RunAsync(default);
    }

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHybridCache();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(Options.Create(new FrostOptions
        {
            ClientId = "test-client",
            RequestSpacing = TimeSpan.Zero,
            MaximumStationDistance = maximumDistance,
        }));
        services.AddScoped(_ => database.CreateContext());
        services.AddSingleton(FacilitiesClient());
        services.AddScoped<ConditionsFacilities>();
        services.AddScoped<FacilityConditionsHistory>();
        services.AddScoped<FacilityConditionsReader>();
        services.AddScoped<FrostFetcher>();
        services.AddSingleton(new FrostClient(new HttpClient(new StubHandler(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            lock (requests) requests.Add(path);
            if (answer(path) is { } custom) return custom;
            var body = path.StartsWith("/sources/", StringComparison.Ordinal) ? stations
                : path.StartsWith("/observations/availableTimeSeries/", StringComparison.Ordinal) ? available
                : observations;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        })) { BaseAddress = FrostClient.BaseAddress }));
        services.AddSingleton(NullLoggerFactory.Instance);
        return services.BuildServiceProvider();
    }

    private IFacilitiesClient FacilitiesClient() => MetForecastFetcherPostgresTests.FacilitiesProxy.Create(
    [
        new FacilityDTO { Id = Outdoor, Name = "Outdoor", Latitude = latitude, Longitude = 5.70001, Elevation = elevation, TimeZone = "Europe/Oslo",
            Environment = FacilityEnvironment.Outdoor, AtmosphericConditions = true },
    ]);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}
