using VeloTime.Module.Conditions.Model;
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
    private double? hallTypical = 294.15;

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
            Assert.Equal(100240, reading.PressureSeaLevel!.Value, 6);
            Assert.Equal(AirDensity.StationPressure(100240, 40, reading.Temperature!.Value), reading.Pressure!.Value, 6);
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
        Assert.Equal(2.1 + AirDensity.ZeroCelsius, hall.OutsideTemperature!.Value, 6);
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
            Assert.Equal(100300, readings[1].PressureSeaLevel!.Value, 6);
        }
        var outdoor = Assert.Single(await ReaderAsync([Outdoor]));
        Assert.Equal(15, outdoor.Time.Hour);
        Assert.Equal(100300, outdoor.PressureSeaLevel!.Value, 6);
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
                    Temperature = 270, RelativeHumidity = 0.8, PressureSeaLevel = seaLevel,
                    FetchedAt = new DateTimeOffset(2026, 12, 18, hour, 0, 0, TimeSpan.Zero).AddMinutes(-40),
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

    // Facility sensors (phase 4).

    private static readonly Guid Installation = Guid.Parse("c0de0000-0000-4000-8000-0000000000b1");

    private async Task<bool> SensorAsync(Guid facility, DateTimeOffset time, double? temperature, double? humidity, double? pressure,
        ConditionsEnvironment placement = ConditionsEnvironment.Indoor, string sensor = "hall")
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<VeloTime.Module.Conditions.Sensors.SensorReadingStore>().StoreAsync(
            new VeloTime.Module.Conditions.Sensors.SensorReading(facility, Installation, sensor, placement, time, temperature, humidity, pressure),
            default);
    }

    [PostgresFact]
    public async Task A_hall_sensor_wins_over_typical_values_and_the_forecast_pressure_until_it_goes_quiet()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        Assert.True(await SensorAsync(Hall, clock.Now.AddMinutes(-2), 291.15, 0.45, 99_000));
        // Redelivered: stored once.
        Assert.True(await SensorAsync(Hall, clock.Now.AddMinutes(-2), 291.15, 0.45, 99_000));
        Assert.True(await SensorAsync(Hall, clock.Now.AddMinutes(-1), 291.25, 0.46, 99_010));

        var hall = Assert.Single(await ReaderAsync([Hall]));
        Assert.Equal(291.25, hall.Temperature);
        Assert.Equal(0.46, hall.RelativeHumidity);
        Assert.Equal(ConditionsSourceKind.FacilitySensor, hall.TemperatureSource);
        Assert.Equal(99_010, hall.Pressure);
        Assert.Equal(ConditionsSourceKind.FacilitySensor, hall.PressureSource);
        Assert.False(hall.AirDensityEstimated);
        Assert.Equal(AirDensity.Of(99_010, 291.25, 0.46), hall.AirDensity!.Value, 9);
        Assert.Equal(clock.Now.AddMinutes(-1), hall.Time);
        // The weather outside still comes from MET, with its credit.
        Assert.Equal(2.1 + AirDensity.ZeroCelsius, hall.OutsideTemperature!.Value, 6);
        Assert.NotNull(hall.Attribution);

        await using (var context = database.CreateContext())
        {
            var source = await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.Kind == ConditionsSourceKind.FacilitySensor);
            Assert.Equal($"{Installation}/hall", source.SensorKey);
            Assert.Equal(ConditionsEnvironment.Indoor, source.Placement);
            Assert.Equal(2, await context.Readings.CountAsync(reading => reading.SourceId == source.Id));
        }

        // Quiet for over 15 minutes: back to the typical hall values and MET's pressure.
        clock.Now = clock.Now.AddMinutes(16);
        hall = Assert.Single(await ReaderAsync([Hall]));
        Assert.Equal(ConditionsSourceKind.Typical, hall.TemperatureSource);
        Assert.Equal(ConditionsSourceKind.MetForecast, hall.PressureSource);
        Assert.True(hall.AirDensityEstimated);
    }

    [PostgresFact]
    public async Task A_sensor_alone_shows_conditions_without_the_MET_credit()
    {
        await database.ResetAsync();
        // A temperature-only probe in a hall MET has not been fetched for: no pressure, so no density.
        Assert.True(await SensorAsync(Hall, clock.Now.AddMinutes(-1), 292.15, null, null));
        var hall = Assert.Single(await ReaderAsync([Hall]));
        Assert.Equal(292.15, hall.Temperature);
        Assert.Equal(EffectiveConditions.DefaultIndoorRelativeHumidity, hall.RelativeHumidity);
        Assert.Null(hall.Pressure);
        Assert.Null(hall.AirDensity);
        Assert.Null(hall.OutsideTemperature);
        Assert.Null(hall.Attribution);

        // A barometer outside the hall gives the pressure.
        Assert.True(await SensorAsync(Hall, clock.Now.AddMinutes(-1), null, null, 98_500, ConditionsEnvironment.Outdoor, "roof"));
        hall = Assert.Single(await ReaderAsync([Hall]));
        Assert.Equal(98_500, hall.Pressure);
        Assert.Equal(AirDensity.Of(98_500, 292.15, EffectiveConditions.DefaultIndoorRelativeHumidity), hall.AirDensity!.Value, 9);
        // Hidden facilities stay hidden.
        Assert.True(await SensorAsync(Off, clock.Now.AddMinutes(-1), 292.15, 0.4, 99_000));
        Assert.Empty(await ReaderAsync([Off]));
    }

    [PostgresFact]
    public async Task The_mean_uses_the_sensor_history()
    {
        await database.ResetAsync();
        for (var hour = 1; hour <= 30; hour++)
            await SensorAsync(Hall, clock.Now.AddHours(-hour), 290.15, 0.4, 100_000);
        await SensorAsync(Hall, clock.Now.AddMinutes(-1), 290.15, 0.4, 101_000);
        var hall = Assert.Single(await ReaderAsync([Hall]));
        Assert.Equal(AirDensity.Of((30 * 100_000 + 101_000) / 31.0, 290.15, 0.4), hall.AirDensityMean!.Value, 9);
    }

    [PostgresFact]
    public async Task Sensor_readings_older_than_30_days_become_hourly_means()
    {
        await database.ResetAsync();
        var old = new DateTimeOffset(2026, 11, 19, 10, 0, 0, TimeSpan.Zero);
        await SensorAsync(Hall, old, 290, 0.40, 100_000);
        await SensorAsync(Hall, old.AddMinutes(20), 291, null, 100_100);
        await SensorAsync(Hall, old.AddMinutes(40), 292, 0.50, 100_200);
        await SensorAsync(Hall, clock.Now.AddMinutes(-1), 293, 0.45, 99_000);

        await using var provider = Services();
        async Task<int> RollUpAsync()
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<VeloTime.Module.Conditions.Sensors.SensorRollup>().RunAsync(default);
        }
        Assert.Equal(3, await RollUpAsync());
        Assert.Equal(0, await RollUpAsync());

        await using var context = database.CreateContext();
        var readings = await context.Readings.AsNoTracking().OrderBy(reading => reading.Time).ToListAsync();
        Assert.Equal(2, readings.Count);
        var hour = readings[0];
        Assert.True(hour.RolledUp);
        Assert.Equal(old, hour.Time);
        Assert.Equal(291, hour.Temperature!.Value, 9);
        Assert.Equal(0.45, hour.RelativeHumidity!.Value, 9);
        Assert.Equal(100_100, hour.Pressure!.Value, 9);
        Assert.Equal(AirDensity.Of(100_100, 291, 0.45), hour.AirDensity!.Value, 9);
        Assert.False(readings[1].RolledUp);
        // A late reading for a rolled-up hour does not overwrite the mean.
        Assert.False(await SensorAsync(Hall, old, 280, 0.4, 100_000));
    }

    private async Task<int> RunAsync()
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MetForecastFetcher>().RunAsync(default);
    }

    [PostgresFact]
    public async Task Hours_lists_started_hours_of_facilities_that_show_conditions()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();

        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<FacilityConditionsReader>();
        var hours = await reader.HoursAsync(clock.Now.AddDays(-1), clock.Now.AddDays(1), default);
        // 15:00 is a forecast for an hour that has not begun yet, so only 14:00 is listed, for both facilities.
        Assert.Equal(new[] { Outdoor, Hall }.Order().ToArray(), hours.Select(hour => hour.FacilityId).ToArray());
        Assert.All(hours, hour => Assert.Equal(14, hour.Time.Hour));
        var hall = hours.Single(hour => hour.FacilityId == Hall);
        Assert.Equal(ConditionsEnvironment.Indoor, hall.Environment);
        Assert.Equal(294.15, hall.Temperature);
        Assert.True(hall.AirDensityEstimated);
        Assert.NotNull(hall.AirDensity);
        var outdoor = hours.Single(hour => hour.FacilityId == Outdoor);
        Assert.Equal(ConditionsSourceKind.MetForecast, outdoor.TemperatureSource);
        Assert.False(outdoor.AirDensityEstimated);

        Assert.Empty(await reader.HoursAsync(clock.Now.AddHours(-5), clock.Now.AddHours(-1), default));
    }

    [PostgresFact]
    public async Task Hours_take_each_sensors_mean_over_the_hour()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        var sensor = Guid.NewGuid();
        var day = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        await using (var context = database.CreateContext())
        {
            context.Sources.Add(new ConditionsSource
            {
                Id = sensor, FacilityId = Hall, Kind = ConditionsSourceKind.FacilitySensor, SensorKey = "x2-finish/bme280",
                Placement = ConditionsEnvironment.Indoor, NextFetchAt = DateTimeOffset.MaxValue,
            });
            // An hour rolled up to its mean, and an hour of per-minute readings.
            context.Readings.Add(new ConditionsReading
            {
                SourceId = sensor, FacilityId = Hall, Time = day.AddHours(12), Temperature = 289.15, RelativeHumidity = 0.4,
                Pressure = 98_900, FetchedAt = day.AddHours(13), RolledUp = true,
            });
            context.Readings.AddRange(
                new ConditionsReading { SourceId = sensor, FacilityId = Hall, Time = day.AddHours(13).AddMinutes(10),
                    Temperature = 290.15, RelativeHumidity = 0.4, Pressure = 99_000, FetchedAt = day.AddHours(13).AddMinutes(10) },
                new ConditionsReading { SourceId = sensor, FacilityId = Hall, Time = day.AddHours(13).AddMinutes(40),
                    Temperature = 292.15, RelativeHumidity = 0.4, Pressure = 99_200, FetchedAt = day.AddHours(13).AddMinutes(40) });
            await context.SaveChangesAsync();
        }
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<FacilityConditionsReader>();

        var hall = (await reader.HoursAsync(day.AddHours(12), clock.Now, default)).Where(hour => hour.FacilityId == Hall).ToList();
        Assert.Equal([12, 13, 14], hall.Select(hour => hour.Time.Hour));
        var measured = hall.Single(hour => hour.Time.Hour == 13);
        Assert.Equal(ConditionsSourceKind.FacilitySensor, measured.TemperatureSource);
        Assert.Equal(291.15, measured.Temperature!.Value, 6);
        Assert.Equal(99_100, measured.Pressure!.Value, 6);
        Assert.False(measured.AirDensityEstimated);
        Assert.NotNull(measured.AirDensity);
        // No MET reading for that hour: the outside weather is unknown.
        Assert.Null(measured.OutsideTemperature);
        Assert.Equal(289.15, hall.Single(hour => hour.Time.Hour == 12).Temperature!.Value, 6);
        // The sensor has no reading in the 14:00 hour: the forecast and the typical hall values stand in.
        Assert.Equal(ConditionsSourceKind.Typical, hall.Single(hour => hour.Time.Hour == 14).TemperatureSource);
    }

    [PostgresFact]
    public async Task History_prefers_a_hall_sensor_to_the_typical_values()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        var day = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        await SensorAsync(Hall, day.AddHours(12).AddMinutes(10), 288.15, 0.4, 98_900);
        await SensorAsync(Hall, day.AddHours(13).AddMinutes(10), 290.15, 0.4, 99_000);
        await SensorAsync(Hall, day.AddHours(13).AddMinutes(40), 292.15, 0.4, 99_200);

        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<FacilityConditionsHistory>();
        var facility = (await history.FacilityAsync(Hall, default))!;

        // The range starts within the 12:00 hour, so that hour is left out for the sensor as it is for MET.
        var hours = await history.ReadAsync(facility, ConditionsBucket.Hour, day.AddHours(12).AddMinutes(5), clock.Now, default);
        Assert.Equal([13, 14], hours.Points.Select(point => point.Time.Hour));
        var measured = hours.Points[0];
        Assert.Equal((1, 1), (measured.Hours, measured.SensorHours));
        Assert.Equal(291.15, measured.Temperature!.Value, 6);
        Assert.Equal(99_100, measured.Pressure!.Value, 6);
        Assert.Equal(AirDensity.Of(99_100, 291.15, 0.4), measured.AirDensity!.Value, 9);
        Assert.Null(measured.OutsideTemperature);
        // The sensor has no reading in the 14:00 hour: the typical values stand in.
        var typical = hours.Points[1];
        Assert.Equal((294.15, 0), (typical.Temperature!.Value, typical.SensorHours));
        Assert.True(hours.AirDensityEstimated);

        var only = await history.ReadAsync(facility, ConditionsBucket.Hour, day.AddHours(13), day.AddHours(14), default);
        Assert.False(only.AirDensityEstimated);

        // A day averages each value over the hours that have it.
        var whole = Assert.Single((await history.ReadAsync(facility, ConditionsBucket.Day, day.AddHours(13), clock.Now, default)).Points);
        Assert.Equal((2, 1), (whole.Hours, whole.SensorHours));
        Assert.Equal((291.15 + 294.15) / 2, whole.Temperature!.Value, 6);
        Assert.Equal(typical.OutsideTemperature!.Value, whole.OutsideTemperature!.Value, 6);

        // Admins see what is stored also with conditions switched off.
        facility.ConditionsOff = true;
        Assert.Equal(2, (await history.ReadAsync(facility, ConditionsBucket.Hour, day.AddHours(13), clock.Now, default)).Points.Count);

        // Three readings in two hours count as two stored hours.
        var source = Assert.Single((await history.StatusAsync(facility, default)).Sources, source => source.Kind == ConditionsSourceKind.FacilitySensor);
        Assert.Equal(2, source.Readings);
        Assert.Equal(day.AddHours(12).AddMinutes(10), source.FirstReading);
    }

    [PostgresFact]
    public async Task Hours_leave_out_forecasts_made_long_before_the_hour()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        var fetched = clock.Now;
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<FacilityConditionsReader>();

        // No fetch since: at 15:40 the 15:00 forecast, fetched at 14:xx, still counts.
        clock.Now = new DateTimeOffset(2026, 12, 20, 15, 40, 0, TimeSpan.Zero);
        Assert.Contains(await reader.HoursAsync(fetched.AddHours(-2), clock.Now, default), hour => hour.Time.Hour == 15);

        // A forecast made more than three hours before its hour is an old guess, not the conditions of that hour.
        await using (var context = database.CreateContext())
            await context.Readings.Where(reading => reading.Time.Hour == 15)
                .ExecuteUpdateAsync(update => update.SetProperty(reading => reading.FetchedAt, fetched.AddHours(-4)));
        var hours = await reader.HoursAsync(fetched.AddHours(-2), clock.Now, default);
        Assert.DoesNotContain(hours, hour => hour.Time.Hour == 15);
        Assert.Contains(hours, hour => hour.Time.Hour == 14);
    }

    [PostgresFact]
    public async Task Forecast_serves_the_hours_ahead_as_the_conditions_now_are_worked_out()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();

        // 14:38: the 15:00 timestep is ahead; the current hour is not part of the forecast.
        var outdoor = (await ForecastAsync(Outdoor))!;
        var hour = Assert.Single(outdoor.Hours);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero), hour.Time);
        Assert.Equal(ConditionsSourceKind.MetForecast, hour.TemperatureSource);
        Assert.Equal(2.4 + AirDensity.ZeroCelsius, hour.Temperature!.Value, 6);
        var pressure = AirDensity.StationPressure(100300, 40, 2.4 + AirDensity.ZeroCelsius);
        Assert.Equal(pressure, hour.Pressure!.Value, 6);
        Assert.Equal(AirDensity.Of(pressure, 2.4 + AirDensity.ZeroCelsius, 0.75), hour.AirDensity!.Value, 9);
        Assert.False(hour.AirDensityEstimated);
        Assert.Equal(clock.Now, outdoor.UpdatedAt);
        Assert.Equal("MET Norway", outdoor.Attribution.Text);

        // A hall: its typical values over MET's pressure, estimated.
        var hall = Assert.Single((await ForecastAsync(Hall))!.Hours);
        Assert.Equal((ConditionsSourceKind.Typical, 294.15, true), (hall.TemperatureSource!.Value, hall.Temperature!.Value, hall.AirDensityEstimated));
        Assert.Equal(2.4 + AirDensity.ZeroCelsius, hall.OutsideTemperature!.Value, 6);

        // Facilities without a forecast, or with conditions off, have none.
        Assert.Null(await ForecastAsync(NoPin));
        Assert.Null(await ForecastAsync(Off));

        // A forecast older than three hours is not served.
        answer = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new ByteArrayContent([]) };
        clock.Now = clock.Now.AddHours(3).AddMinutes(-30);
        Assert.Null(await ForecastAsync(Outdoor));
    }

    [PostgresFact]
    public async Task Forecast_holds_a_hall_sensor_steady_without_typical_values()
    {
        await database.ResetAsync();
        hallTypical = null;
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        Assert.Null(Assert.Single((await ForecastAsync(Hall))!.Hours).AirDensity);

        Assert.True(await SensorAsync(Hall, clock.Now.AddMinutes(-1), 291.25, 0.46, 99_010));
        var hour = Assert.Single((await ForecastAsync(Hall))!.Hours);
        Assert.Equal((ConditionsSourceKind.Typical, 291.25, 0.46, true),
            (hour.TemperatureSource!.Value, hour.Temperature!.Value, hour.RelativeHumidity!.Value, hour.AirDensityEstimated));
        // The pressure ahead is MET's, brought up to the hall's elevation: a sensor has no forecast.
        Assert.Equal(AirDensity.StationPressure(100300, 100, 2.4 + AirDensity.ZeroCelsius), hour.Pressure!.Value, 6);
    }

    [PostgresFact]
    public async Task Past_and_current_reads_leave_out_hours_ahead_and_guesses_left_by_a_fetch_outage()
    {
        await database.ResetAsync();
        await RunAsync();
        clock.Now = clock.Now.AddMinutes(3);
        await RunAsync();
        var hour = new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero);
        await using (var context = database.CreateContext())
        {
            var source = (await context.Sources.AsNoTracking().SingleAsync(candidate => candidate.FacilityId == Outdoor)).Id;
            ConditionsReading Reading(DateTimeOffset time, double temperature, DateTimeOffset fetched)
            {
                var pressure = AirDensity.StationPressure(101000, 40, temperature);
                return new ConditionsReading
                {
                    SourceId = source, FacilityId = Outdoor, Time = time, Temperature = temperature, RelativeHumidity = 0.5,
                    PressureSeaLevel = 101000, Pressure = pressure, AirDensity = AirDensity.Of(pressure, temperature, 0.5),
                    FetchedAt = fetched,
                };
            }
            // A month of fetched hours (11 to 40 hours ago, each fetched an hour ahead) and nine hours a fetch outage
            // left with a cold guess made a day before (2 to 10 hours ago).
            for (var back = 11; back <= 40; back++)
                context.Readings.Add(Reading(hour.AddHours(-back), 280, hour.AddHours(-back - 1)));
            for (var back = 2; back <= 10; back++)
                context.Readings.Add(Reading(hour.AddHours(-back), 250, hour.AddHours(-back - 24)));
            // An hour far ahead, as each fetch now stores 48 hours.
            context.Readings.Add(Reading(hour.AddHours(40), 230, clock.Now));
            await context.SaveChangesAsync();
        }

        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<FacilityConditionsReader>();
        var history = scope.ServiceProvider.GetRequiredService<FacilityConditionsHistory>();

        // The 30-day mean: the fetched hours up to now only.
        var outdoor = Assert.Single(await reader.CurrentAsync([Outdoor], default));
        await using (var context = database.CreateContext())
        {
            var readings = await context.Readings.AsNoTracking()
                .Where(reading => reading.FacilityId == Outdoor && reading.Time <= clock.Now).ToListAsync();
            var expected = readings.Where(EffectiveConditions.ForecastCountsFor).Average(reading => reading.AirDensity!.Value);
            Assert.Equal(expected, outdoor.AirDensityMean!.Value, 9);
            Assert.NotEqual(readings.Average(reading => reading.AirDensity!.Value), outdoor.AirDensityMean!.Value, 4);
        }
        Assert.Equal(hour, outdoor.Time);

        // The hours Statistics copies and the admin history: neither the guesses nor any hour ahead.
        bool Stale(DateTimeOffset time) => time > hour.AddHours(-11) && time < hour.AddHours(-1);
        var copied = (await reader.HoursAsync(hour.AddDays(-2), hour.AddDays(3), default))
            .Where(row => row.FacilityId == Outdoor).Select(row => row.Time).ToList();
        Assert.Contains(hour, copied);
        Assert.DoesNotContain(copied, time => time > clock.Now || Stale(time));
        var facility = (await history.FacilityAsync(Outdoor, default))!;
        var points = (await history.ReadAsync(facility, ConditionsBucket.Hour, hour.AddDays(-2), hour.AddDays(3), default))
            .Points.Select(point => point.Time).ToList();
        Assert.Contains(hour, points);
        Assert.Contains(hour.AddHours(-11), points);
        Assert.DoesNotContain(points, time => time > clock.Now || Stale(time));

        // The forecast is the only read of the hours ahead.
        Assert.Contains(hour.AddHours(40), (await reader.ForecastAsync(Outdoor, default))!.Hours.Select(row => row.Time));
    }

    private async Task<FacilityConditionsForecastDTO?> ForecastAsync(Guid id)
    {
        await using var provider = Services();
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FacilityConditionsReader>().ForecastAsync(id, default);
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
        services.AddScoped<VeloTime.Module.Conditions.Sensors.SensorReadingStore>();
        services.AddScoped<VeloTime.Module.Conditions.Sensors.SensorRollup>();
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
                Environment = FacilityEnvironment.Indoor, AtmosphericConditions = true, IndoorTemperature = hallTypical },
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

    /// <summary>Answers <see cref="IFacilitiesClient.ListFacilitiesAsync"/> only.</summary>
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
            targetMethod?.Name == nameof(IFacilitiesClient.ListFacilitiesAsync)
                ? Task.FromResult(facilities)
                : throw new NotSupportedException(targetMethod?.Name);
    }
}
