using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Public busy hours and conditions profile (api/statistics-public-patterns-contract.md): anonymous, counts and air
/// density only, 402 for hidden facilities. Busy hours share the admin heatmap's grouping (SQL on PostgreSQL, memory on
/// SQLite), so both providers run the same expectations.
/// </summary>
public sealed class PublicFacilityPatternsEndpointTests
{
    // Sunday 29 November 2026, 13:00 in Oslo (UTC+1).
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Facility = PublicStatisticsTestHost.Facility;
    private static readonly Guid Ada = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid Hidden = Guid.Parse("40000000-0000-0000-0000-000000000002");

    private static string Url(Guid facility, string path) => $"/api/statistics/public/facilities/{facility:D}/{path}";

    [PublicStatisticsPostgreSqlFact]
    public Task BusyHoursOnPostgreSql() => BusyHours(postgres: true);

    [Fact]
    public Task BusyHoursInMemory() => BusyHours(postgres: false);

    private static async Task BusyHours(bool postgres)
    {
        await using var host = await Host(postgres);
        await host.MutateAsync(async storage =>
        {
            storage.AddRange(
                // Tuesday 18:00 local in two weeks: a public rider, a private rider and an unowned transponder all count.
                Session(Ada, null, new(2026, 11, 10, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 10, 17, 50, 0, TimeSpan.Zero)),
                Session(Hidden, null, new(2026, 11, 17, 17, 10, 0, TimeSpan.Zero), new(2026, 11, 17, 17, 40, 0, TimeSpan.Zero)),
                Session(null, Guid.NewGuid(), new(2026, 11, 17, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 17, 17, 30, 0, TimeSpan.Zero)),
                // Monday 11:00 local once: too few rider-hours to show.
                Session(Ada, null, new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero), new(2026, 11, 16, 10, 30, 0, TimeSpan.Zero)),
                // This week (from Monday 23 November) is not whole yet; another facility never counts.
                Session(Ada, null, new(2026, 11, 24, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 24, 17, 50, 0, TimeSpan.Zero)),
                Session(Ada, null, Now.AddMinutes(-30), Now.AddMinutes(-1)),
                Session(Ada, null, new(2026, 11, 17, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 17, 17, 50, 0, TimeSpan.Zero), PublicStatisticsTestHost.OtherFacility));
            await storage.SaveChangesAsync();
        });
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);

        // Four whole weeks up to this week's Monday (23 November local); 26 October is after the daylight saving change.
        var fourWeeks = (await anonymous.GetFromJsonAsync<PublicBusyHoursDTO>(Url(Facility, "busy-hours?weeks=4&timeZone=Europe/Oslo")))!;
        Assert.Equal((4, "Europe/Oslo"), (fourWeeks.Weeks, fourWeeks.TimeZone));
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 23, 0, 0, TimeSpan.Zero), fourWeeks.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 23, 0, 0, TimeSpan.Zero), fourWeeks.To);
        // Three rider-hours over four Tuesdays is 0.75, rounded to one decimal; the single Monday visit is left out.
        Assert.Equal([(2, 18, 0.8)], fourWeeks.Hours.Select(hour => (hour.DayOfWeek, hour.Hour, hour.AverageRiders)).ToArray());

        var halfYear = (await anonymous.GetFromJsonAsync<PublicBusyHoursDTO>(Url(Facility, "busy-hours?weeks=26&timeZone=Europe/Oslo")))!;
        Assert.Equal([(2, 18, 0.1)], halfYear.Hours.Select(hour => (hour.DayOfWeek, hour.Hour, hour.AverageRiders)).ToArray());

        // The default is eight weeks in Oslo time.
        var defaults = (await anonymous.GetFromJsonAsync<PublicBusyHoursDTO>(Url(Facility, "busy-hours")))!;
        Assert.Equal((8, "Europe/Oslo"), (defaults.Weeks, defaults.TimeZone));
        Assert.Equal([(2, 18, 0.4)], defaults.Hours.Select(hour => (hour.DayOfWeek, hour.Hour, hour.AverageRiders)).ToArray());
    }

    [Fact]
    public async Task BusyHoursStartAtTheOpening()
    {
        await using var host = await Host(postgres: false);
        await host.MutateAsync(async storage =>
        {
            // Three riders before either opening below (Saturday 24 October 10:00 local), and three rider-hours after
            // them on Tuesday 18:00 local.
            for (var i = 0; i < 3; i++)
                storage.Add(Session(null, Guid.NewGuid(), new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero), new(2026, 10, 24, 8, 30, 0, TimeSpan.Zero)));
            storage.AddRange(
                Session(Ada, null, new(2026, 11, 10, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 10, 17, 30, 0, TimeSpan.Zero)),
                Session(Ada, null, new(2026, 11, 17, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 17, 17, 30, 0, TimeSpan.Zero)),
                Session(Hidden, null, new(2026, 11, 17, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 17, 17, 30, 0, TimeSpan.Zero)));
            await storage.SaveChangesAsync();
        });
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);

        // Opened Monday 2 November: the period starts at Tuesday 3 November's local midnight, two whole weeks before this
        // week's Monday, too short to show.
        host.Visibility.OfficialFrom[Facility] = new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
        var tooSoon = (await anonymous.GetFromJsonAsync<PublicBusyHoursDTO>(Url(Facility, "busy-hours?weeks=8")))!;
        Assert.Equal((2, new DateTimeOffset(2026, 11, 2, 23, 0, 0, TimeSpan.Zero)), (tooSoon.Weeks, tooSoon.From));
        Assert.Empty(tooSoon.Hours);

        // Opened Saturday 24 October at noon local: from Sunday 25 October, four whole weeks; the Saturday riders before
        // the opening are left out, and the Tuesdays average over the four Tuesdays in the period.
        host.Visibility.OfficialFrom[Facility] = new DateTimeOffset(2026, 10, 24, 10, 0, 0, TimeSpan.Zero);
        var opened = (await anonymous.GetFromJsonAsync<PublicBusyHoursDTO>(Url(Facility, "busy-hours?weeks=8")))!;
        Assert.Equal((4, new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.Zero)), (opened.Weeks, opened.From));
        Assert.Equal([(2, 18, 0.8)], opened.Hours.Select(hour => (hour.DayOfWeek, hour.Hour, hour.AverageRiders)).ToArray());
    }

    [PublicStatisticsPostgreSqlFact]
    public Task ConditionsProfileOnPostgreSql() => ConditionsProfile(postgres: true);

    [Fact]
    public Task ConditionsProfileInMemory() => ConditionsProfile(postgres: false);

    private static async Task ConditionsProfile(bool postgres)
    {
        await using var host = await Host(postgres);
        await host.MutateAsync(async storage =>
        {
            // October and November at 1.25 kg/m³, Tuesday 10 November thin all day (1.125): binary-exact values.
            for (var hour = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc); hour < Now.UtcDateTime; hour = hour.AddHours(1))
                storage.Add(Hour(Facility, hour, hour.Date == new DateTime(2026, 11, 10) ? 1.125 : 1.25,
                    estimated: hour == new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc)));
            // Hours without a density and other facilities never count.
            storage.Add(new FacilityConditionsHour { FacilityId = PublicStatisticsTestHost.OtherFacility, HourStart = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc), AirDensity = 1.0 });
            await storage.SaveChangesAsync();
        });
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);

        var november = (await anonymous.GetFromJsonAsync<PublicConditionsProfileDTO>(
            Url(Facility, "conditions-profile?from=2026-11-01T00:00:00Z&to=2026-11-29T00:00:00Z&timeZone=UTC")))!;
        Assert.Equal(28 * 24, november.Hours);
        Assert.Equal(("Indoor", true), (november.Environment, november.Estimated));
        Assert.Equal((1.2455, 1.125, 1.25), (november.MeanAirDensity, november.LowestAirDensity, november.HighestAirDensity));
        // Only 10 November's 24 hours were below the 30 days before them.
        Assert.Equal(Math.Round(24.0 / (28 * 24), 3), november.ShareBelowRecentMean);
        var month = Assert.Single(november.ByMonth);
        Assert.Equal((2026, 11, 28 * 24, 1.2455), (month.Year, month.Month, month.Hours, month.MeanAirDensity));
        Assert.Equal(7 * 24, november.ByWeekdayHour.Count);
        var tuesdayMidnight = november.ByWeekdayHour.Single(cell => cell.DayOfWeek == 2 && cell.Hour == 0);
        Assert.Equal((4, 1.2188, 1.125, 1.25),
            (tuesdayMidnight.Hours, tuesdayMidnight.MeanAirDensity, tuesdayMidnight.LowestAirDensity, tuesdayMidnight.HighestAirDensity));
        Assert.Equal(5, november.FastestDays.Count);
        Assert.Equal((new DateOnly(2026, 11, 10), 24, 1.125), (november.FastestDays[0].Date, november.FastestDays[0].Hours, november.FastestDays[0].MeanAirDensity));
        Assert.Equal(new DateOnly(2026, 11, 1), november.FastestDays[1].Date);
        Assert.Equal("MET Norway", november.Attribution?.Text);

        // The default period: the last 365 days up to the current hour.
        var year = (await anonymous.GetFromJsonAsync<PublicConditionsProfileDTO>(Url(Facility, "conditions-profile")))!;
        Assert.Equal((Now.AddDays(-365), Now), (year.From, year.To));
        Assert.Equal("Europe/Oslo", year.TimeZone);
        Assert.Equal((31 + 28) * 24 + 12, year.Hours);
        Assert.Equal([(2026, 10), (2026, 11)], year.ByMonth.Select(m => (m.Year, m.Month)).ToArray());

        // Both ends round down to whole hours.
        var rounded = (await anonymous.GetFromJsonAsync<PublicConditionsProfileDTO>(
            Url(Facility, "conditions-profile?from=2026-11-01T00:30:00Z&to=2026-11-29T00:59:59Z&timeZone=UTC")))!;
        Assert.Equal((november.From, november.To, november.Hours), (rounded.From, rounded.To, rounded.Hours));

        // A period without hours has no values and no credit.
        var empty = (await anonymous.GetFromJsonAsync<PublicConditionsProfileDTO>(
            Url(Facility, "conditions-profile?from=2026-01-01T00:00:00Z&to=2026-02-01T00:00:00Z")))!;
        Assert.Equal((0, null, null, null), (empty.Hours, empty.MeanAirDensity, empty.ShareBelowRecentMean, empty.Attribution));
        Assert.Empty(empty.FastestDays);
    }

    [Fact]
    public async Task HiddenFacilitiesArePaymentRequired()
    {
        await using var host = await Host(postgres: false);
        host.Visibility.Hide(Facility);
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await anonymous.GetAsync(Url(Facility, "busy-hours"))).StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await anonymous.GetAsync(Url(Facility, "conditions-profile"))).StatusCode);
    }

    [Theory]
    [InlineData("busy-hours?weeks=3")]
    [InlineData("busy-hours?weeks=27")]
    [InlineData("busy-hours?timeZone=Nowhere/Land")]
    [InlineData("conditions-profile?timeZone=Nowhere/Land")]
    [InlineData("conditions-profile?from=2026-11-02T00:00:00Z&to=2026-11-01T00:00:00Z")]
    [InlineData("conditions-profile?from=2025-01-01T00:00:00Z&to=2026-11-01T00:00:00Z")]
    [InlineData("conditions-profile?from=2026-12-01T00:00:00Z")]
    public async Task RejectsInvalidPeriodsAndZones(string query)
    {
        await using var host = await Host(postgres: false);
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.GetAsync(Url(Facility, query))).StatusCode);
    }

    private static Task<PublicStatisticsTestHost> Host(bool postgres) =>
        PublicStatisticsTestHost.CreateAsync(postgres, services => services.AddSingleton<TimeProvider>(new FixedTime(Now)));

    private static FacilityConditionsHour Hour(Guid facility, DateTime hour, double density, bool estimated) => new()
    {
        FacilityId = facility, HourStart = hour, Environment = "Indoor", Pressure = 100_000, Temperature = 293.15,
        RelativeHumidity = 0.4, TemperatureSource = estimated ? "Typical" : "MetForecast", AirDensity = density,
        AirDensityEstimated = estimated, SyncedAtUtc = hour
    };

    private static RidingSession Session(Guid? profile, Guid? transponder, DateTimeOffset start, DateTimeOffset end, Guid? facility = null) => new()
    {
        Id = Guid.NewGuid(), TransponderId = transponder ?? Guid.NewGuid(), FacilityId = facility ?? Facility,
        StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(),
        TimeStart = start.UtcDateTime, TimeEnd = end.UtcDateTime, DistanceMetres = 1_000, MovingTime = end - start,
        PassingCount = 10, StatsProfileUserId = profile
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
