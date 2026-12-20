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
    private double maximumDistance = 50_000;

    [PostgresFact]
    public async Task Backfill_picks_the_nearest_station_fetches_a_month_at_a_time_and_then_follows()
    {
        await database.ResetAsync();
        await StartAsync(clock.Now.AddDays(-70));
        Assert.Equal(1, await RunAsync());

        // One station lookup, then 31 + 31 + 8 days of observations.
        Assert.StartsWith("/sources/v0.jsonld", requests[0]);
        Assert.Equal(3, requests.Count(request => request.StartsWith("/observations/", StringComparison.Ordinal)));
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
            Assert.All(readings, reading => Assert.Equal(AirDensity.StationPressure(reading.PressureSeaLevel, 40, reading.Temperature),
                reading.Pressure!.Value, 6));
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
        Assert.Equal("No MET Norway weather station with air pressure within 5 km.", source.LastError);
        Assert.Equal(clock.Now.AddDays(1), source.NextFetchAt);
        Assert.Single(requests);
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

    private async Task StartAsync(DateTimeOffset from)
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<FacilityConditionsHistory>();
        var frost = scope.ServiceProvider.GetRequiredService<FrostFetcher>();
        var facility = (await history.FacilityAsync(Outdoor, default))!;
        Assert.True(frost.Available(facility));
        await frost.StartAsync(facility, from, default);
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
        services.AddScoped<FrostFetcher>();
        services.AddSingleton(new FrostClient(new HttpClient(new StubHandler(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            lock (requests) requests.Add(path);
            var body = path.StartsWith("/sources/", StringComparison.Ordinal) ? stations : FrostTests.ObservationsSample;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        })) { BaseAddress = FrostClient.BaseAddress }));
        services.AddSingleton(NullLoggerFactory.Instance);
        return services.BuildServiceProvider();
    }

    private static IFacilitiesClient FacilitiesClient() => MetForecastFetcherPostgresTests.FacilitiesProxy.Create(
    [
        new FacilityDTO { Id = Outdoor, Name = "Outdoor", Latitude = 58.89999, Longitude = 5.70001, Elevation = 40, TimeZone = "Europe/Oslo",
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
