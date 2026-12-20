using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Conditions.Met;
using VeloTime.Module.Conditions.Service;
using VeloTime.Module.Facilities.Client;

namespace VeloTime.Module.Conditions.Api.Test;

/// <summary>The fetch round and the reader against PostgreSQL: scheduling, claims, 304s and the hourly history.</summary>
public sealed class MetForecastFetcherPostgresTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly Guid Outdoor = Guid.Parse("c0de0000-0000-4000-8000-0000000000a1");
    private static readonly Guid Hall = Guid.Parse("c0de0000-0000-4000-8000-0000000000a2");
    private static readonly Guid NoPin = Guid.Parse("c0de0000-0000-4000-8000-0000000000a3");
    private static readonly Guid Off = Guid.Parse("c0de0000-0000-4000-8000-0000000000a4");

    private readonly MutableClock clock = new(new DateTimeOffset(2026, 12, 20, 14, 35, 0, TimeSpan.Zero));
    private readonly List<HttpRequestMessage> requests = [];
    private Func<HttpRequestMessage, HttpResponseMessage> answer = _ => Forecast();
    private double? outdoorElevation = 40;

    [PostgresFact]
    public async Task First_round_schedules_sources_and_the_next_round_fetches_each_facility_once()
    {
        await database.ResetAsync();
        Assert.Equal(0, await RunAsync());
        await using (var context = database.CreateContext())
        {
            var sources = await context.Sources.AsNoTracking().ToListAsync();
            Assert.Equal(new[] { Outdoor, Hall }.Order().ToArray(), sources.Select(source => source.FacilityId).Order().ToArray());
            Assert.All(sources, source => Assert.InRange(source.NextFetchAt, clock.Now, clock.Now.AddMinutes(2)));
        }

        clock.Now = clock.Now.AddMinutes(3);
        Assert.Equal(2, await RunAsync());
        Assert.Equal(2, requests.Count);
        Assert.Contains(requests, request => request.RequestUri!.Query == "?lat=58.8999&lon=5.7&altitude=40");
        Assert.Equal(0, await RunAsync());

        await using (var context = database.CreateContext())
        {
            var readings = await context.Readings.AsNoTracking().Where(candidate => candidate.FacilityId == Outdoor)
                .OrderBy(candidate => candidate.Time).ToListAsync();
            // The current hour and the hours ahead that the forecast had (the sample stops at 15:00).
            Assert.Equal([14, 15], readings.Select(candidate => candidate.Time.Hour).ToArray());
            var reading = readings[0];
            Assert.Equal(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero), reading.Time);
            Assert.Equal(100240, reading.PressureSeaLevel, 6);
            Assert.Equal(AirDensity.StationPressure(100240, 40, reading.Temperature), reading.Pressure!.Value, 6);
            Assert.NotNull(reading.AirDensity);
            var source = await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.FacilityId == Outdoor);
            Assert.Null(source.ClaimedUntil);
            Assert.Null(source.LastError);
            Assert.Equal("compact?lat=58.8999&lon=5.7&altitude=40", source.LastQuery);
            // Expires is sooner than the minimum refresh, so the minimum wins (plus up to 5 minutes of jitter).
            Assert.InRange(source.NextFetchAt, clock.Now.AddMinutes(55), clock.Now.AddMinutes(60));
        }

        var conditions = await ReaderAsync([Outdoor, Hall, NoPin, Off]);
        Assert.Equal(new[] { Outdoor, Hall }.Order().ToArray(), conditions.Select(item => item.FacilityId).Order().ToArray());
        var hall = conditions.Single(item => item.FacilityId == Hall);
        Assert.Equal(294.15, hall.Temperature);
        Assert.True(hall.AirDensityEstimated);
        Assert.Equal(2.1 + AirDensity.ZeroCelsius, hall.OutsideTemperature, 6);
    }

    [PostgresFact]
    public async Task A_200_stores_the_hours_ahead_and_a_304_only_confirms_them()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        await using (var context = database.CreateContext())
        {
            var hours = await context.Readings.AsNoTracking().Where(reading => reading.FacilityId == Outdoor)
                .OrderBy(reading => reading.Time).Select(reading => reading.Time.Hour).ToListAsync();
            Assert.Equal([14, 15], hours);
        }
        requests.Clear();

        // Next hour: MET says nothing changed. The 15:00 timestep stored with the 200 is now the current one.
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified) { Content = new ByteArrayContent([]) };
        clock.Now = clock.Now.AddMinutes(61);
        Assert.Equal(2, await RunAsync());
        Assert.All(requests, request => Assert.NotNull(request.Headers.IfModifiedSince));

        await using (var context = database.CreateContext())
        {
            var readings = await context.Readings.AsNoTracking().Where(reading => reading.FacilityId == Outdoor)
                .OrderBy(reading => reading.Time).ToListAsync();
            Assert.Equal([14, 15], readings.Select(reading => reading.Time.Hour).ToArray());
            Assert.NotEqual(clock.Now, readings[0].FetchedAt);
            Assert.Equal(clock.Now, readings[1].FetchedAt);
            Assert.Equal(100300, readings[1].PressureSeaLevel, 6);
        }
        var outdoor = Assert.Single(await ReaderAsync([Outdoor]));
        Assert.Equal(15, outdoor.Time.Hour);
        Assert.Equal(100300, outdoor.PressureSeaLevel, 6);
    }

    [PostgresFact]
    public async Task Garbled_response_fails_one_source_and_waits_before_retrying()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>", Encoding.UTF8, "application/json") };
        Assert.Equal(2, await RunAsync());
        await using var context = database.CreateContext();
        var sources = await context.Sources.AsNoTracking().ToListAsync();
        Assert.All(sources, source =>
        {
            Assert.StartsWith("MET's response could not be read", source.LastError);
            Assert.Null(source.ClaimedUntil);
            Assert.Equal(clock.Now.AddMinutes(15), source.NextFetchAt);
        });
    }

    [PostgresFact]
    public async Task Mean_comes_from_a_day_of_stored_hours()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        Guid source;
        await using (var context = database.CreateContext())
        {
            source = (await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.FacilityId == Outdoor)).Id;
            for (var hours = 1; hours <= 30; hours++)
            {
                var pressure = AirDensity.StationPressure(101000, 40, 280);
                context.Readings.Add(new VeloTime.Module.Conditions.Model.ConditionsReading
                {
                    SourceId = source, FacilityId = Outdoor, Time = new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero).AddHours(-hours),
                    Temperature = 280, RelativeHumidity = 0.5, PressureSeaLevel = 101000, Pressure = pressure,
                    AirDensity = AirDensity.Of(pressure, 280, 0.5), FetchedAt = clock.Now.AddHours(-hours),
                });
            }
            await context.SaveChangesAsync();
        }
        var outdoor = Assert.Single(await ReaderAsync([Outdoor]));
        await using (var context = database.CreateContext())
        {
            var expected = await context.Readings.Where(reading => reading.FacilityId == Outdoor && reading.Time <= clock.Now)
                .AverageAsync(reading => reading.AirDensity!.Value);
            Assert.Equal(expected, outdoor.AirDensityMean!.Value, 9);
        }
    }

    [PostgresFact]
    public async Task A_new_elevation_is_fetched_at_once_and_works_the_stored_hours_out_again()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        Guid source;
        await using (var context = database.CreateContext())
        {
            source = (await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.FacilityId == Outdoor)).Id;
            var pressure = AirDensity.StationPressure(101000, 40, 280);
            context.Readings.Add(new VeloTime.Module.Conditions.Model.ConditionsReading
            {
                SourceId = source, FacilityId = Outdoor, Time = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero),
                Temperature = 280, RelativeHumidity = 0.5, PressureSeaLevel = 101000, Pressure = pressure,
                AirDensity = AirDensity.Of(pressure, 280, 0.5), FetchedAt = clock.Now.AddHours(-4),
            });
            await context.SaveChangesAsync();
        }

        // Not due for most of an hour, but a new elevation is a new request: fetched in the next round.
        // Within two cache lifetimes of the last fetch the change waits: another replica may still hold old settings.
        outdoorElevation = 900;
        clock.Now = clock.Now.AddMinutes(1);
        requests.Clear();
        Assert.Equal(0, await RunAsync());
        clock.Now = clock.Now.AddMinutes(4);
        Assert.Equal(1, await RunAsync());
        Assert.Contains("altitude=900", Assert.Single(requests).RequestUri!.Query);

        await using (var context = database.CreateContext())
        {
            var old = await context.Readings.AsNoTracking().SingleAsync(reading => reading.SourceId == source && reading.Time.Hour == 10);
            var expected = AirDensity.StationPressure(101000, 900, 280);
            Assert.Equal(expected, old.Pressure!.Value, 6);
            Assert.Equal(AirDensity.Of(expected, 280, 0.5), old.AirDensity!.Value, 9);
        }
    }

    [PostgresFact]
    public async Task History_shows_stored_hours_up_to_now_and_sums_days_in_the_facility_zone()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        await using (var context = database.CreateContext())
        {
            var hall = (await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.FacilityId == Hall)).Id;
            // 22:00 and 23:00 UTC on 18 December are 23:00 and 00:00 in Oslo: two local days.
            foreach (var (hour, seaLevel) in new[] { (22, 100000.0), (23, 101000.0) })
                context.Readings.Add(new VeloTime.Module.Conditions.Model.ConditionsReading
                {
                    SourceId = hall, FacilityId = Hall, Time = new DateTimeOffset(2026, 12, 18, hour, 0, 0, TimeSpan.Zero),
                    Temperature = 270, RelativeHumidity = 0.8, PressureSeaLevel = seaLevel, FetchedAt = clock.Now.AddDays(-2),
                });
            await context.SaveChangesAsync();
        }

        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<FacilityConditionsHistory>();
        var facility = (await history.FacilityAsync(Hall, default))!;
        facility.TimeZone = "Europe/Oslo";
        var from = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);

        var hours = await history.ReadAsync(facility, ConditionsBucket.Hour, from, to, default);
        // The 15:00 timestep is stored but ahead of now (14:38), so it is left out.
        Assert.Equal([22, 23, 14], hours.Points.Select(point => point.Time.Hour).ToArray());
        Assert.True(hours.AirDensityEstimated);
        var first = hours.Points[0];
        var pressure = AirDensity.StationPressure(100000, 100, 270);
        Assert.Equal(pressure, first.Pressure!.Value, 6);
        Assert.Equal(294.15, first.Temperature!.Value, 6);
        Assert.Equal(AirDensity.Of(pressure, 294.15, EffectiveConditions.DefaultIndoorRelativeHumidity), first.AirDensity!.Value, 9);

        var days = await history.ReadAsync(facility, ConditionsBucket.Day, from, to, default);
        Assert.Equal("day", days.Bucket);
        Assert.Equal(
            [new DateTimeOffset(2026, 12, 17, 23, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 18, 23, 0, 0, TimeSpan.Zero),
             new DateTimeOffset(2026, 12, 19, 23, 0, 0, TimeSpan.Zero)],
            days.Points.Select(point => point.Time).ToArray());
        Assert.Equal([1, 1, 1], days.Points.Select(point => point.Hours).ToArray());

        var status = await history.StatusAsync(facility, default);
        var source = Assert.Single(status.Sources);
        Assert.Equal(ConditionsSourceKind.MetForecast, source.Kind);
        Assert.Equal(3, source.Readings);
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 22, 0, 0, TimeSpan.Zero), source.FirstReading);
        Assert.Equal(14, source.LastReading!.Value.Hour);
        Assert.True(status.Enabled);
        Assert.True(status.HasLocation);
    }

    [PostgresFact]
    public async Task Failures_are_kept_and_retried_later()
    {
        await database.ResetAsync();
        await RunAsync();
        answer = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        clock.Now = clock.Now.AddMinutes(3);
        Assert.Equal(2, await RunAsync());
        await using var context = database.CreateContext();
        var source = await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.FacilityId == Outdoor);
        Assert.Equal("MET answered 429.", source.LastError);
        Assert.Equal(clock.Now.AddHours(1), source.NextFetchAt);
        Assert.Null(source.ClaimedUntil);
        Assert.Empty(await context.Readings.ToListAsync());
        Assert.Empty(await ReaderAsync([Outdoor]));
    }

    [PostgresFact]
    public async Task Replicas_running_at_once_fetch_each_facility_once()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        var gate = new TaskCompletionSource();
        answer = _ =>
        {
            gate.Task.Wait(TimeSpan.FromSeconds(5));
            return Forecast();
        };
        var first = Task.Run(RunAsync);
        var second = Task.Run(RunAsync);
        await Task.Delay(500);
        gate.SetResult();
        var fetched = await Task.WhenAll(first, second);
        Assert.Equal(2, fetched.Sum());
        lock (requests) Assert.Equal(2, requests.Count);
    }

    private async Task<int> RunAsync()
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MetForecastFetcher>().RunAsync(default);
    }

    private async Task<IReadOnlyList<FacilityConditionsDTO>> ReaderAsync(IReadOnlyCollection<Guid> ids)
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FacilityConditionsReader>().CurrentAsync(ids, default);
    }

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHybridCache();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(Options.Create(new MetForecastOptions { Contact = "test@example.invalid" }));
        services.AddSingleton(Options.Create(new VeloTime.Module.Conditions.Frost.FrostOptions()));
        services.AddScoped(_ => database.CreateContext());
        services.AddSingleton(FacilitiesClient());
        services.AddScoped<ConditionsFacilities>();
        services.AddScoped<FacilityConditionsReader>();
        services.AddScoped<FacilityConditionsHistory>();
        services.AddScoped<MetForecastFetcher>();
        services.AddSingleton(new MetForecastClient(new HttpClient(new StubHandler(request =>
        {
            lock (requests) requests.Add(request);
            return answer(request);
        })) { BaseAddress = MetForecastClient.BaseAddress }));
        services.AddSingleton(NullLoggerFactory.Instance);
        return services.BuildServiceProvider();
    }

    private IFacilitiesClient FacilitiesClient()
    {
        ICollection<FacilityDTO> facilities =
        [
            new() { Id = Outdoor, Name = "Outdoor", Latitude = 58.89999, Longitude = 5.70001, Elevation = outdoorElevation, TimeZone = "Europe/Oslo",
                Environment = FacilityEnvironment.Outdoor, AtmosphericConditions = true },
            new() { Id = Hall, Name = "Hall", Latitude = 59.9, Longitude = 10.7, Elevation = 100,
                Environment = FacilityEnvironment.Indoor, AtmosphericConditions = true, IndoorTemperature = 294.15 },
            new() { Id = NoPin, Name = "No pin", Environment = FacilityEnvironment.Indoor, AtmosphericConditions = true },
            new() { Id = Off, Name = "Off", Latitude = 60, Longitude = 11, Environment = FacilityEnvironment.Indoor,
                AtmosphericConditions = false },
        ];
        return FacilitiesProxy.Create(facilities);
    }

    private static HttpResponseMessage Forecast()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(MetForecastTests.Sample, Encoding.UTF8, "application/json"),
        };
        response.Content.Headers.Expires = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        response.Content.Headers.LastModified = new DateTimeOffset(2026, 12, 20, 14, 12, 0, TimeSpan.Zero);
        return response;
    }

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

    /// <summary>Answers <see cref="IFacilitiesClient.FacilityAllAsync"/> only.</summary>
    public class FacilitiesProxy : DispatchProxy
    {
        private ICollection<FacilityDTO> facilities = [];

        public static IFacilitiesClient Create(ICollection<FacilityDTO> facilities)
        {
            var client = DispatchProxy.Create<IFacilitiesClient, FacilitiesProxy>();
            ((FacilitiesProxy)(object)client).facilities = facilities;
            return client;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IFacilitiesClient.FacilityAllAsync)
                ? Task.FromResult(facilities)
                : throw new NotSupportedException(targetMethod?.Name);
    }
}
