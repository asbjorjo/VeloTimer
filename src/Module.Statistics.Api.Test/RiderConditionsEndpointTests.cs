using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Session conditions and the rider's results against air density (docs/atmospheric-conditions-plan.md, phase 3).</summary>
public sealed class RiderConditionsEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private static readonly DateTime Now = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddHours(-12), DateTimeKind.Utc);
    private static readonly Guid Facility = Guid.Parse("10000000-0000-0000-0000-0000000000c1");
    private static readonly Guid Other = Guid.Parse("10000000-0000-0000-0000-0000000000c2");
    private readonly Guid rider = Guid.NewGuid();
    private readonly StatisticsItem flying = new() { Id = Guid.NewGuid(), Name = "Flying 200 m", Distance = 200 };

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();
    public Task DisposeAsync()
    {
        factory.Visibility.Reset();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Session_conditions_average_the_hours_the_session_touched()
    {
        var (thin, dense, bare) = await SeedAsync();
        using var client = RiderClient();

        var conditions = (await client.GetFromJsonAsync<RiderSessionConditionsDTO>($"/api/statistics/me/sessions/{thin.Id}/conditions"))!;
        // 10:20-11:00 touches the 10:00 hour only.
        Assert.Equal(1, conditions.Hours);
        Assert.Equal(1.18, conditions.AirDensity!.Value, 9);
        Assert.True(conditions.AirDensityEstimated);
        Assert.Equal("Indoor", conditions.Environment);
        Assert.Equal("Typical", conditions.TemperatureSource);
        Assert.Equal(291.15, conditions.Temperature);
        // The 30-day reference: 48 hours at 1.20 plus the session hours.
        Assert.NotNull(conditions.AirDensityReference);
        Assert.InRange(conditions.AirDensityReference!.Value, 1.19, 1.21);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/statistics/me/sessions/{bare.Id}/conditions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/statistics/me/sessions/{Guid.NewGuid()}/conditions")).StatusCode);
        // The coach route answers the same.
        using var coach = CoachClient();
        var same = await coach.GetAsync($"/api/statistics/riders/{rider}/riding-sessions/{dense.Id}/conditions");
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(1.22, (await same.Content.ReadFromJsonAsync<RiderSessionConditionsDTO>())!.AirDensity!.Value, 9);
        using var stranger = StrangerClient();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await stranger.GetAsync($"/api/statistics/riders/{rider}/riding-sessions/{dense.Id}/conditions")).StatusCode);
    }

    [Fact]
    public async Task One_typical_hour_makes_the_session_temperature_typical()
    {
        var (thin, _, _) = await SeedAsync();
        using var client = RiderClient();
        async Task<string?> SourceAsync(string? before, double? beforeTemperature, string? last, double? lastTemperature)
        {
            using var scope = factory.Services.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var hour = thin.TimeStart.Date.AddHours(thin.TimeStart.Hour);
            await storage.Set<RidingSession>().Where(s => s.Id == thin.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.TimeEnd, hour.AddMinutes(90)));
            foreach (var (start, source, temperature) in new[] { (hour, before, beforeTemperature), (hour.AddHours(1), last, lastTemperature) })
            {
                await storage.Set<FacilityConditionsHour>().Where(h => h.FacilityId == Facility && h.HourStart == start).ExecuteDeleteAsync();
                var row = ConditionsHour(start, 1.18);
                (row.TemperatureSource, row.Temperature) = (source, temperature);
                storage.Add(row);
            }
            await storage.SaveChangesAsync();
            var conditions = (await client.GetFromJsonAsync<RiderSessionConditionsDTO>($"/api/statistics/me/sessions/{thin.Id}/conditions"))!;
            Assert.Equal(2, conditions.Hours);
            return conditions.TemperatureSource;
        }

        Assert.Equal("Typical", await SourceAsync("Typical", 291.15, "FacilitySensor", 295.15));
        Assert.Equal("Typical", await SourceAsync("Typical", 291.15, null, null));
        Assert.Equal("FacilitySensor", await SourceAsync("FacilitySensor", 295.15, null, null));
        Assert.Equal("FacilitySensor", await SourceAsync("MetForecast", 291.15, "FacilitySensor", 295.15));
    }

    [Fact]
    public async Task The_export_service_account_reads_the_session_conditions_and_riders_do_not()
    {
        var (thin, _, bare) = await SeedAsync();
        using var client = RiderClient();
        var root = $"/api/statistics/export/riders/{rider}/riding-sessions";
        using var service = factory.CreateClient();
        service.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        service.DefaultRequestHeaders.Add("X-Test-Username", "service-account-velotime.export.api");
        service.DefaultRequestHeaders.Add("X-Test-Role", "export-api");

        var response = await service.GetAsync($"{root}/{thin.Id}/conditions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(await client.GetStringAsync($"/api/statistics/me/sessions/{thin.Id}/conditions"), await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await service.GetAsync($"{root}/{bare.Id}/conditions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await service.GetAsync($"/api/statistics/export/riders/{Guid.NewGuid()}/riding-sessions/{thin.Id}/conditions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{root}/{thin.Id}/conditions")).StatusCode);
        factory.Visibility.Hide(Facility);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await service.GetAsync($"{root}/{thin.Id}/conditions")).StatusCode);
    }

    [Fact]
    public async Task Analysis_lists_best_results_with_density_and_adjusted_times()
    {
        var (thin, dense, bare) = await SeedAsync();
        using var client = RiderClient();

        var analysis = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions"))!;
        Assert.Equal(3, analysis.Sessions);
        Assert.Equal(1, analysis.SessionsWithoutConditions);
        Assert.Equal([dense.Id, thin.Id], analysis.Points.Select(p => p.SessionId));
        var thinPoint = analysis.Points.Single(p => p.SessionId == thin.Id);
        Assert.Equal(TimeSpan.FromSeconds(11.5), thinPoint.Duration); // the better of the session's two
        Assert.Equal(1.18, thinPoint.AirDensity, 9);
        // Thinner air than the reference: the adjusted time is slower; denser air: faster.
        Assert.True(thinPoint.AdjustedDuration > thinPoint.Duration);
        var densePoint = analysis.Points.Single(p => p.SessionId == dense.Id);
        Assert.True(densePoint.AdjustedDuration < densePoint.Duration);
        Assert.Equal(RiderConditionsEndpoints.Adjusted(densePoint.Duration, 1.22, densePoint.ReferenceAirDensity), densePoint.AdjustedDuration);
        Assert.Equal([(1.22, 1.23), (1.18, 1.19)], analysis.Bands.Select(b => (b.AirDensityFrom, b.AirDensityTo)));
        Assert.Equal(thin.Id, analysis.Bands[1].BestSessionId);

        using var coach = CoachClient();
        Assert.Equal(await (await client.GetAsync($"/api/statistics/me/items/{flying.Id}/conditions")).Content.ReadAsStringAsync(),
            await (await coach.GetAsync($"/api/statistics/riders/{rider}/items/{flying.Id}/conditions")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/statistics/me/items/{flying.Id}/conditions?limit=0")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{Guid.NewGuid()}/conditions"))!.Points);
    }

    [Fact]
    public async Task Analysis_falls_back_to_an_earlier_hour_of_the_session_and_to_the_points_mean()
    {
        // A session over two hours whose result ends in an hour without conditions: the hour before stands in.
        var session = Session(Now.Date.AddDays(-5).AddHours(9).AddMinutes(30));
        session.TimeEnd = session.TimeStart.AddMinutes(90);
        var config = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = flying, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid()
        };
        var profile = new StatsProfile { UserId = rider, ProfileName = "Me", IsPublic = false };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(session);
            storage.Add(Entry(session, config, profile, 11.9, minutes: 50)); // ends 10:20, the 10:00 hour has no row
            storage.Add(ConditionsHour(Now.Date.AddDays(-5).AddHours(9), 1.19));
            await storage.SaveChangesAsync();
        }
        using var client = RiderClient();

        var analysis = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions"))!;
        var point = Assert.Single(analysis.Points);
        Assert.Equal(1.19, point.AirDensity, 9);
        // One hour of conditions is under the 24 hours a facility reference needs: the points' own mean stands in.
        Assert.Equal(1.19, point.ReferenceAirDensity, 9);
        Assert.Equal(point.Duration, point.AdjustedDuration);
        AssertUsed(Assert.Single(analysis.Reference!.Facilities!), Facility, "Average", 1.19, null);
        Assert.Equal(0, analysis.SessionsWithoutConditions);
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=501")]
    [InlineData("from=2026-12-02T00:00:00Z&to=2026-12-01T00:00:00Z")]
    public async Task Analysis_rejects_bad_limits_and_periods(string query)
    {
        using var client = RiderClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/statistics/me/items/{flying.Id}/conditions?{query}")).StatusCode);
    }

    [Fact]
    public async Task Analysis_limits_to_the_period_and_the_latest_sessions()
    {
        var (thin, dense, _) = await SeedAsync();
        using var client = RiderClient();
        var since = Uri.EscapeDataString(new DateTimeOffset(Now.Date.AddHours(1), TimeSpan.Zero).ToString("o"));
        var today = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions?from={since}"))!;
        Assert.Equal([thin.Id], today.Points.Select(p => p.SessionId));
        var latest = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions?limit=1"))!;
        Assert.Equal(1, latest.Sessions);
        Assert.Equal([thin.Id], latest.Points.Select(p => p.SessionId));
        Assert.DoesNotContain(dense.Id, latest.Points.Select(p => p.SessionId));
    }

    [Fact]
    public async Task Strangers_and_hidden_facilities_get_nothing()
    {
        var (thin, _, _) = await SeedAsync();
        using var stranger = StrangerClient();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await stranger.GetAsync($"/api/statistics/riders/{rider}/items/{flying.Id}/conditions")).StatusCode);

        using var client = RiderClient();
        factory.Visibility.Hide(Facility);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await client.GetAsync($"/api/statistics/me/sessions/{thin.Id}/conditions")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions"))!.Points);
    }

    [Fact]
    public async Task Analysis_normalises_to_a_chosen_facility_average()
    {
        await SeedAsync();
        await SeedOtherAsync();
        using var client = RiderClient();

        var analysis = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>(
            $"/api/statistics/me/items/{flying.Id}/conditions?referenceFacilityId={Other}"))!;
        Assert.All(analysis.Points, p => Assert.Equal(1.10, p.ReferenceAirDensity, 9));
        Assert.All(analysis.Points, p => Assert.Equal(RiderConditionsEndpoints.Adjusted(p.Duration, p.AirDensity, 1.10), p.AdjustedDuration));
        Assert.Equal(new RiderConditionsReferenceDTO("Facility", "Average", Other, analysis.Reference!.AirDensity, null, false),
            analysis.Reference with { Facilities = null });
        Assert.Equal(1.10, analysis.Reference.AirDensity!.Value, 9);
        AssertUsed(Assert.Single(analysis.Reference.Facilities!), Other, "Average", 1.10, null);

        // The default stays each result's own facility, described as such.
        var own = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions"))!;
        Assert.Equal(("Own", "Average", (Guid?)null), (own.Reference!.Kind, own.Reference.Conditions, own.Reference.FacilityId));
        Assert.InRange(own.Reference.AirDensity!.Value, 1.19, 1.21);
        AssertUsed(Assert.Single(own.Reference.Facilities!), Facility, "Average", own.Points[0].ReferenceAirDensity, null);
    }

    [Fact]
    public async Task Analysis_normalises_to_current_conditions()
    {
        await SeedAsync();
        await SeedOtherAsync();
        var recent = DateTime.SpecifyKind(DateTime.UtcNow.AddHours(-2), DateTimeKind.Utc);
        recent = new DateTime(recent.Year, recent.Month, recent.Day, recent.Hour, 0, 0, DateTimeKind.Utc);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(ConditionsHour(recent.AddHours(-1), 1.16, Other));
            storage.Add(ConditionsHour(recent, 1.15, Other));
            await storage.SaveChangesAsync();
        }
        using var client = RiderClient();

        var other = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>(
            $"/api/statistics/me/items/{flying.Id}/conditions?referenceFacilityId={Other}&referenceConditions=Current"))!;
        Assert.All(other.Points, p => Assert.Equal(1.15, p.ReferenceAirDensity, 9));
        Assert.Equal("Current", other.Reference!.Conditions);
        Assert.Equal(new DateTimeOffset(recent), other.Reference.Time);
        AssertUsed(Assert.Single(other.Reference.Facilities!), Other, "Current", 1.15, new DateTimeOffset(recent));

        // Without an hour in the last day, the rider's own facility's average stands in, and the answer says so.
        var own = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>(
            $"/api/statistics/me/items/{flying.Id}/conditions?referenceConditions=current"))!;
        var latestOwn = DateTime.SpecifyKind(Now.Date.AddHours(10), DateTimeKind.Utc); // the seeded thin hour
        if (latestOwn >= DateTime.UtcNow - RiderConditionsEndpoints.CurrentWindow)
        {
            Assert.False(own.Reference!.AverageFallback);
            Assert.All(own.Points, p => Assert.Equal(1.18, p.ReferenceAirDensity, 9));
        }
        else
        {
            Assert.True(own.Reference!.AverageFallback);
            Assert.All(own.Points, p => Assert.InRange(p.ReferenceAirDensity, 1.19, 1.21));
            Assert.Equal("Average", Assert.Single(own.Reference.Facilities!).Conditions);
        }
    }

    [Fact]
    public async Task Analysis_rejects_a_reference_facility_without_conditions()
    {
        await SeedAsync();
        using var client = RiderClient();
        factory.Visibility.WebsiteUntil[Other] = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.GetAsync($"/api/statistics/me/items/{flying.Id}/conditions?referenceFacilityId={Other}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.GetAsync($"/api/statistics/me/items/{flying.Id}/conditions?referenceFacilityId={Other}&referenceConditions=Current")).StatusCode);
        factory.Visibility.Hide(Other);
        Assert.Equal(HttpStatusCode.PaymentRequired,
            (await client.GetAsync($"/api/statistics/me/items/{flying.Id}/conditions?referenceFacilityId={Other}")).StatusCode);
    }

    [Theory]
    [InlineData("referenceAirDensity=1.2", 1.2)]
    // The standard atmosphere at sea level: 101325 Pa, 15 °C, dry.
    [InlineData("referenceElevation=0", 1.2250)]
    // The standard atmosphere's pressure at 1000 m (89875 Pa) at 20 °C instead of its 8.5 °C.
    [InlineData("referenceElevation=1000&referenceTemperature=293.15", 1.0680)]
    [InlineData("referencePressure=100000&referenceTemperature=293.15", 1.1883)]
    [InlineData("referencePressure=100000&referenceTemperature=293.15&referenceHumidity=0.5", 1.1831)]
    // 1013.25 hPa at sea level is about 1001.3 hPa at 100 m and 20 °C.
    [InlineData("referenceSeaLevelPressure=101325&referenceElevation=100&referenceTemperature=293.15", 1.1901)]
    // −50 °C typed in the picker arrives as 223.14999999999998 K.
    [InlineData("referenceElevation=0&referenceTemperature=223.14999999999998", 1.5818)]
    public async Task Analysis_normalises_to_custom_values(string query, double density)
    {
        await SeedAsync();
        using var client = RiderClient();
        var analysis = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions?{query}"))!;
        Assert.Equal("Custom", analysis.Reference!.Kind);
        Assert.Equal(density, analysis.Reference.AirDensity!.Value, 3);
        Assert.Null(analysis.Reference.Facilities);
        Assert.All(analysis.Points, p => Assert.Equal(analysis.Reference.AirDensity!.Value, p.ReferenceAirDensity, 9));
    }

    [Theory]
    [InlineData("referencePressure=100000")]
    [InlineData("referenceTemperature=293.15")]
    [InlineData("referenceAirDensity=1.2&referenceTemperature=293.15")]
    [InlineData("referenceSeaLevelPressure=101325&referenceTemperature=293.15")]
    [InlineData("referenceAirDensity=2")]
    [InlineData("referenceElevation=0&referenceHumidity=1.5")]
    [InlineData("referenceElevation=0&referenceConditions=Current")]
    [InlineData("referenceConditions=Yesterday")]
    // 400 hPa at 60 °C is about 0.42 kg/m³: below what a typed density may be.
    [InlineData("referencePressure=40000&referenceTemperature=333.15")]
    public async Task Analysis_rejects_meaningless_custom_combinations(string query)
    {
        using var client = RiderClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/statistics/me/items/{flying.Id}/conditions?{query}")).StatusCode);
    }

    [Fact]
    public async Task Analysis_lists_the_conditions_used_at_each_own_facility()
    {
        await SeedAsync();
        await SeedOtherAsync();
        var elsewhere = Session(Now.Date.AddDays(-2).AddHours(10).AddMinutes(20), Other);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var item = await storage.Set<StatisticsItem>().SingleAsync(i => i.Id == flying.Id);
            var profile = await storage.Set<StatsProfile>().SingleAsync(p => p.UserId == rider);
            var config = new SimpleStatisticsItemConfig
            {
                Id = Guid.NewGuid(), StatisticsItem = item, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid()
            };
            storage.Add(elsewhere);
            storage.Add(Entry(elsewhere, config, profile, 11.7, item: item));
            await storage.SaveChangesAsync();
        }
        using var client = RiderClient();

        var analysis = (await client.GetFromJsonAsync<RiderConditionsAnalysisDTO>($"/api/statistics/me/items/{flying.Id}/conditions"))!;
        Assert.Null(analysis.Reference!.AirDensity); // no single density
        // The facility with the most points first, each with the density its points were adjusted to.
        Assert.Equal([Facility, Other], analysis.Reference.Facilities!.Select(f => f.FacilityId));
        Assert.All(analysis.Points, p => Assert.Equal(p.ReferenceAirDensity,
            analysis.Reference.Facilities!.Single(f => f.FacilityId == p.FacilityId).AirDensity, 9));
        AssertUsed(analysis.Reference.Facilities![1], Other, "Average", 1.10, null);
    }

    private static void AssertUsed(RiderConditionsReferenceFacilityDTO used, Guid facility, string conditions, double density,
        DateTimeOffset? time)
    {
        Assert.Equal((facility, conditions, time, true), (used.FacilityId, used.Conditions, used.Time, used.AirDensityEstimated));
        Assert.Equal(density, used.AirDensity, 9);
        Assert.Equal(100_000, used.Pressure!.Value, 6);
        Assert.Equal(291.15, used.Temperature!.Value, 6);
        Assert.Equal(0.5, used.RelativeHumidity!.Value, 6);
    }

    private async Task SeedOtherAsync()
    {
        factory.Visibility.WebsiteUntil[Other] = DateTimeOffset.UtcNow.AddDays(1);
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        for (var hour = Now.Date.AddDays(-3); hour < Now.Date.AddDays(-1); hour = hour.AddHours(1))
            storage.Add(ConditionsHour(hour, 1.10, Other));
        await storage.SaveChangesAsync();
    }

    [Theory]
    [InlineData(1.2, 1.2)]
    [InlineData(1.2099, 1.2)]
    [InlineData(1.21, 1.21)]
    public void Bands_are_floor_aligned(double density, double band) => Assert.Equal(band, RiderConditionsEndpoints.Band(density));

    [Fact]
    public void Adjusted_time_follows_the_cube_root_of_the_density_ratio()
    {
        // 1 % thinner air than the reference: about 0.33 % faster, so the adjusted time is about 0.33 % slower.
        var adjusted = RiderConditionsEndpoints.Adjusted(TimeSpan.FromSeconds(12), 0.99, 1.0);
        Assert.Equal(12 * Math.Cbrt(1 / 0.99), adjusted.TotalSeconds, 6);
    }

    private async Task<(RidingSession Thin, RidingSession Dense, RidingSession Bare)> SeedAsync()
    {
        var thin = Session(Now.Date.AddHours(10).AddMinutes(20));
        var dense = Session(Now.Date.AddDays(-1).AddHours(10).AddMinutes(20));
        var bare = Session(Now.Date.AddDays(-40).AddHours(10));
        var config = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = flying, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid()
        };
        var profile = new StatsProfile { UserId = rider, ProfileName = "Me", IsPublic = false };
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(thin, dense, bare);
        storage.AddRange(
            Entry(thin, config, profile, 12),
            Entry(thin, config, profile, 11.5, minutes: 10),
            Entry(dense, config, profile, 11.8),
            Entry(bare, config, profile, 12.2));
        // Two days of hours at 1.20, then the sessions' hours.
        for (var hour = Now.Date.AddDays(-3); hour < Now.Date.AddDays(-1); hour = hour.AddHours(1))
            storage.Add(ConditionsHour(hour, 1.20));
        storage.Add(ConditionsHour(Now.Date.AddHours(10), 1.18));
        storage.Add(ConditionsHour(Now.Date.AddDays(-1).AddHours(10), 1.22));
        await storage.SaveChangesAsync();
        return (thin, dense, bare);
    }

    private RidingSession Session(DateTime start, Guid? facility = null) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = facility ?? Facility, StartPassingId = Guid.NewGuid(),
        EndPassingId = Guid.NewGuid(), TimeStart = start, TimeEnd = start.AddMinutes(40), PassingCount = 10, SampleCount = 9,
        DistanceMetres = 1000, MovingTime = TimeSpan.FromMinutes(2), MaxSpeed = 16.5, ValidEntryCount = 1,
        StatsProfileUserId = rider
    };

    private StatisticsEntry Entry(RidingSession session, StatisticsItemConfig config, StatsProfile profile, double seconds,
        int minutes = 5, StatisticsItem? item = null)
    {
        var end = session.TimeStart.AddMinutes(minutes);
        return new()
        {
            Id = Guid.NewGuid(), StatisticsItem = item ?? flying, StatisticsItemConfig = config, StatsProfile = profile,
            TransponderId = session.TransponderId, Facility = new() { Id = session.FacilityId }, SessionId = session.Id,
            TimeStart = end.AddSeconds(-seconds), TimeEnd = end, Duration = TimeSpan.FromSeconds(seconds),
            Speed = 200 / seconds, DistanceMetres = 200, IsValid = true
        };
    }

    private static FacilityConditionsHour ConditionsHour(DateTime hour, double density, Guid? facility = null) => new()
    {
        FacilityId = facility ?? Facility, HourStart = DateTime.SpecifyKind(hour, DateTimeKind.Utc), Environment = "Indoor",
        Pressure = 100_000, Temperature = 291.15, RelativeHumidity = 0.5, TemperatureSource = "Typical",
        OutsideTemperature = 275.15, OutsideRelativeHumidity = 0.8, AirDensity = density, AirDensityEstimated = true,
        SyncedAtUtc = DateTime.UtcNow,
    };

    private HttpClient RiderClient()
    {
        factory.Visibility.WebsiteUntil[Facility] = DateTimeOffset.UtcNow.AddDays(1);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", rider.ToString());
        return client;
    }

    private HttpClient CoachClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", "8ebd6131-4f50-4182-9cde-3f4a5b6c7d8e");
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"rider.view|rider|{rider:D}");
        return client;
    }

    private HttpClient StrangerClient()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        return client;
    }
}
