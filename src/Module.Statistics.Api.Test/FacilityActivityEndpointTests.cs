using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Facility activity for the admin overview (api/statistics-facility-activity-contract.md): every session counts,
/// private and unowned too; buckets are local to the facility's time zone; PostgreSQL groups in SQL and SQLite in memory,
/// so both run the same expectations.
/// </summary>
public sealed class FacilityActivityEndpointTests
{
    // Sunday 29 November 2026, 13:00 in Oslo (UTC+1).
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Facility = PublicStatisticsTestHost.Facility;
    private static readonly Guid Ada = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid Hidden = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Unowned = Guid.Parse("40000000-0000-0000-0000-000000000003");

    private static string Url(Guid facility, string query = "") =>
        $"/api/statistics/admin/facilities/{facility:D}/activity{query}";

    [PublicStatisticsPostgreSqlFact]
    public Task SeriesAndHeatmapOnPostgreSql() => SeriesAndHeatmap(postgres: true);

    [Fact]
    public Task SeriesAndHeatmapInMemory() => SeriesAndHeatmap(postgres: false);

    private static async Task SeriesAndHeatmap(bool postgres)
    {
        await using var host = await Host(postgres);
        await host.MutateAsync(async storage =>
        {
            storage.AddRange(
                // Today (Sunday) in Oslo: Ada twice, an unowned transponder just after local midnight.
                Session(Ada, null, Now.AddHours(-4), Now.AddHours(-3), 10_000, TimeSpan.FromMinutes(50)),
                Session(Ada, null, Now.AddMinutes(-30), Now.AddMinutes(-1), 5_000, TimeSpan.FromMinutes(25)),
                Session(null, Unowned, new(2026, 11, 28, 23, 30, 0, TimeSpan.Zero), new(2026, 11, 28, 23, 50, 0, TimeSpan.Zero), 2_000, TimeSpan.FromMinutes(20)),
                // Saturday 23:30 local, a private profile: counts, on Saturday.
                Session(Hidden, null, new(2026, 11, 28, 22, 30, 0, TimeSpan.Zero), new(2026, 11, 28, 23, 0, 0, TimeSpan.Zero), 3_000, TimeSpan.FromMinutes(30)),
                // Last Sunday 11:00-12:30 local: the previous period.
                Session(Ada, null, new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero), new(2026, 11, 22, 11, 30, 0, TimeSpan.Zero), 7_000, TimeSpan.FromMinutes(80)),
                // Another facility never counts.
                Session(Ada, null, Now.AddMinutes(-10), Now, 1_000, TimeSpan.FromMinutes(10), PublicStatisticsTestHost.OtherFacility));
            await storage.SaveChangesAsync();
        });
        using var client = Client(host, AccessPermissions.TimingView, Facility);

        var days = (await client.GetFromJsonAsync<FacilityActivitySeriesDTO>(Url(Facility, "?bucket=day&count=7&timeZone=Europe/Oslo")))!;
        Assert.Equal(7, days.Buckets.Count);
        Assert.Equal(7, days.Previous.Count);
        // Local midnight in Oslo is 23:00 UTC the day before.
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 23, 0, 0, TimeSpan.Zero), days.Buckets[^1].Start);
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 23, 0, 0, TimeSpan.Zero), days.Buckets[0].Start);
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 23, 0, 0, TimeSpan.Zero), days.Previous[0].Start);
        var today = days.Buckets[^1];
        Assert.Equal((2, 3), (today.Riders, today.Sessions));
        Assert.Equal(17_000, today.DistanceMetres, 6);
        Assert.Equal(TimeSpan.FromMinutes(95), today.RideTime);
        var saturday = days.Buckets[^2];
        Assert.Equal((1, 1), (saturday.Riders, saturday.Sessions));
        Assert.Equal((1, 7_000d), (days.Previous[^1].Sessions, days.Previous[^1].DistanceMetres));
        Assert.Equal(4, days.Buckets.Sum(bucket => bucket.Sessions));
        Assert.Equal(1, days.ActiveNow);
        Assert.Equal(Now.AddMinutes(-1), days.LastPassingAt);
        Assert.Equal(TimeSpan.FromMinutes(2), days.ActiveWindow);
        Assert.Equal(Now, days.AsOfUtc);

        var weeks = (await client.GetFromJsonAsync<FacilityActivitySeriesDTO>(Url(Facility, "?bucket=week&count=2&timeZone=Europe/Oslo")))!;
        // Weeks start on Monday 23 November local; last Sunday is in the week before.
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 23, 0, 0, TimeSpan.Zero), weeks.Buckets[^1].Start);
        Assert.Equal((3, 4), (weeks.Buckets[^1].Riders, weeks.Buckets[^1].Sessions));
        Assert.Equal(1, weeks.Buckets[0].Sessions);

        var hours = (await client.GetFromJsonAsync<FacilityActivitySeriesDTO>(Url(Facility, "?bucket=hour&count=24&timeZone=UTC")))!;
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero), hours.Buckets[^1].Start);
        Assert.Equal(1, hours.Buckets.Single(bucket => bucket.Start == new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero)).Sessions);
        Assert.Equal(1, hours.Buckets.Single(bucket => bucket.Start == new DateTimeOffset(2026, 11, 29, 11, 0, 0, TimeSpan.Zero)).Sessions);

        var heatmap = (await client.GetFromJsonAsync<FacilityActivityHeatmapDTO>(Url(Facility, "/heatmap?weeks=1&timeZone=Europe/Oslo")))!;
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 23, 0, 0, TimeSpan.Zero), heatmap.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 23, 0, 0, TimeSpan.Zero), heatmap.To);
        Assert.Equal([(6, 23, 1d), (7, 11, 1d), (7, 12, 1d)],
            heatmap.Cells.Select(cell => (cell.DayOfWeek, cell.Hour, cell.AverageRiders)).ToArray());

        // Dates: Sunday 22 to Saturday 28 November local, both whole days; today's sessions are after the period.
        const string lastWeek = "from=2026-11-21T23:00:00Z&to=2026-11-28T23:00:00Z";
        var dated = (await client.GetFromJsonAsync<FacilityActivitySeriesDTO>(Url(Facility, $"?bucket=day&{lastWeek}&timeZone=Europe/Oslo")))!;
        Assert.Equal((7, 7), (dated.Buckets.Count, dated.Previous.Count));
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 23, 0, 0, TimeSpan.Zero), dated.Buckets[0].Start);
        Assert.Equal(new DateTimeOffset(2026, 11, 14, 23, 0, 0, TimeSpan.Zero), dated.Previous[0].Start);
        Assert.Equal((1, 1), (dated.Buckets[0].Sessions, dated.Buckets[^1].Sessions));
        Assert.Equal(2, dated.Buckets.Sum(bucket => bucket.Sessions));

        // The heatmap over the same dates matches the whole-week read.
        var datedHeatmap = (await client.GetFromJsonAsync<FacilityActivityHeatmapDTO>(Url(Facility, $"/heatmap?{lastWeek}&timeZone=Europe/Oslo")))!;
        Assert.Equal((heatmap.From, heatmap.To), (datedHeatmap.From, datedHeatmap.To));
        Assert.Equal(heatmap.Cells.Select(cell => (cell.DayOfWeek, cell.Hour, cell.AverageRiders)).ToArray(),
            datedHeatmap.Cells.Select(cell => (cell.DayOfWeek, cell.Hour, cell.AverageRiders)).ToArray());

        // The series' period (the last 24 hours up to now): each weekday and hour falls in it once.
        var lastDay = (await client.GetFromJsonAsync<FacilityActivityHeatmapDTO>(Url(Facility, "/heatmap?bucket=hour&count=24&timeZone=UTC")))!;
        Assert.Equal((new DateTimeOffset(2026, 11, 28, 13, 0, 0, TimeSpan.Zero), Now), (lastDay.From, lastDay.To));
        Assert.Equal([(6, 22, 1d), (6, 23, 2d), (7, 8, 1d), (7, 9, 1d), (7, 11, 1d)],
            lastDay.Cells.Select(cell => (cell.DayOfWeek, cell.Hour, cell.AverageRiders)).ToArray());

        // A session running past the end of the dated period still counts in the hours inside it.
        var saturdayNight = (await client.GetFromJsonAsync<FacilityActivityHeatmapDTO>(Url(Facility, "/heatmap?from=2026-11-27T23:00:00Z&to=2026-11-28T23:00:00Z&timeZone=Europe/Oslo")))!;
        Assert.Equal([(6, 23, 1d)], saturdayNight.Cells.Select(cell => (cell.DayOfWeek, cell.Hour, cell.AverageRiders)).ToArray());

        // Two weeks of dates ending today: each weekday falls in it twice (today only up to now), so one rider is 0.5.
        var twoWeeks = (await client.GetFromJsonAsync<FacilityActivityHeatmapDTO>(Url(Facility, "/heatmap?from=2026-11-15T23:00:00Z&to=2026-11-29T23:00:00Z&timeZone=Europe/Oslo")))!;
        Assert.Equal(Now, twoWeeks.To);
        Assert.Equal((7, 11, 0.5), twoWeeks.Cells.Single(cell => cell.DayOfWeek == 7 && cell.Hour == 11) is var sunday
            ? (sunday.DayOfWeek, sunday.Hour, sunday.AverageRiders) : default);
    }

    [PublicStatisticsPostgreSqlFact]
    public Task CachedRowsOnPostgreSql() => CachedRows(postgres: true);

    [Fact]
    public Task CachedRowsInMemory() => CachedRows(postgres: false);

    /// <summary>With reuse on, the grouped rows come from the cache until it expires; the now-counts stay live.</summary>
    private static async Task CachedRows(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres,
            services => services.AddSingleton<TimeProvider>(new FixedTime(Now)), facilityActivityCacheSeconds: 300);
        await host.MutateAsync(async storage =>
        {
            storage.Add(Session(Ada, null, new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero), new(2026, 11, 22, 11, 30, 0, TimeSpan.Zero), 7_000, TimeSpan.FromMinutes(80)));
            await storage.SaveChangesAsync();
        });
        using var client = Client(host, AccessPermissions.TimingView, Facility);
        const string live = "?bucket=day&count=30&timeZone=Europe/Oslo";
        const string past = "?bucket=day&from=2026-11-21T23:00:00Z&to=2026-11-28T23:00:00Z&timeZone=Europe/Oslo";
        async Task<(int Live, int Past, int LiveCells, int PastCells, int ActiveNow)> Read()
        {
            var series = (await client.GetFromJsonAsync<FacilityActivitySeriesDTO>(Url(Facility, live)))!;
            var dated = (await client.GetFromJsonAsync<FacilityActivitySeriesDTO>(Url(Facility, past)))!;
            var heatmap = (await client.GetFromJsonAsync<FacilityActivityHeatmapDTO>(Url(Facility, "/heatmap" + live)))!;
            var datedHeatmap = (await client.GetFromJsonAsync<FacilityActivityHeatmapDTO>(Url(Facility, "/heatmap" + past.Replace("bucket=day&", ""))))!;
            return (series.Buckets.Sum(b => b.Sessions), dated.Buckets.Sum(b => b.Sessions), heatmap.Cells.Count, datedHeatmap.Cells.Count, series.ActiveNow);
        }
        Assert.Equal((1, 1, 2, 2, 0), await Read());

        await host.MutateAsync(async storage =>
        {
            storage.AddRange(
                Session(Ada, null, new(2026, 11, 24, 17, 0, 0, TimeSpan.Zero), new(2026, 11, 24, 18, 0, 0, TimeSpan.Zero), 5_000, TimeSpan.FromMinutes(50)),
                Session(Hidden, null, Now.AddMinutes(-20), Now.AddMinutes(-1), 4_000, TimeSpan.FromMinutes(19)));
            await storage.SaveChangesAsync();
        });
        // Rows reused (the new sessions are not counted yet), riders on track now read live.
        Assert.Equal((1, 1, 2, 2, 1), await Read());
    }

    [PublicStatisticsPostgreSqlFact]
    public Task AttentionOnPostgreSql() => Attention(postgres: true);

    [Fact]
    public Task AttentionInMemory() => Attention(postgres: false);

    private static async Task Attention(bool postgres)
    {
        await using var host = await Host(postgres);
        var (cleared, flagged, old, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await host.MutateAsync(async storage =>
        {
            // Warned, then a good session later: cleared.
            var warnedThenGood = Session(null, cleared, Now.AddDays(-3), Now.AddDays(-3).AddHours(1), 1_000, TimeSpan.FromMinutes(50));
            var good = Session(null, cleared, Now.AddDays(-1), Now.AddDays(-1).AddHours(1), 1_000, TimeSpan.FromMinutes(50));
            // Warned in its latest session: flagged.
            var earlier = Session(null, flagged, Now.AddDays(-5), Now.AddDays(-5).AddHours(1), 1_000, TimeSpan.FromMinutes(50));
            var latest = Session(null, flagged, Now.AddDays(-2), Now.AddDays(-2).AddHours(1), 1_000, TimeSpan.FromMinutes(50));
            // Warned too long ago, and warned at another facility.
            var stale = Session(null, old, Now.AddDays(-20), Now.AddDays(-20).AddHours(1), 1_000, TimeSpan.FromMinutes(50));
            var elsewhere = Session(null, other, Now.AddDays(-1), Now.AddDays(-1).AddHours(1), 1_000, TimeSpan.FromMinutes(50), PublicStatisticsTestHost.OtherFacility);
            storage.AddRange(warnedThenGood, good, earlier, latest, stale, elsewhere);
            storage.AddRange(Warning(warnedThenGood), Warning(latest), Warning(stale), Warning(elsewhere));
            storage.AddRange(
                new RecomputeRequest { FacilityId = Facility, Reason = RecomputeReason.Configuration },
                new RecomputeRequest { FacilityId = Facility, FromUtc = Now.AddDays(-1).UtcDateTime, Reason = RecomputeReason.Configuration },
                new RecomputeRequest { FacilityId = PublicStatisticsTestHost.OtherFacility, Reason = RecomputeReason.Configuration });
            await storage.SaveChangesAsync();
        });
        using var client = Client(host, AccessPermissions.FacilityManage, Facility);

        var attention = (await client.GetFromJsonAsync<FacilityAttentionDTO>($"/api/statistics/admin/facilities/{Facility:D}/attention"))!;
        Assert.Equal([flagged], attention.LowBatteryTransponders);
        Assert.Equal((14, 2, Now), (attention.Days, attention.RecomputeRequests, attention.AsOfUtc));
        Assert.Equal(Now.AddDays(-1).AddHours(1), attention.LastPassingAt);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/statistics/admin/facilities/{Facility:D}/attention?days=31")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/statistics/admin/facilities/{PublicStatisticsTestHost.OtherFacility:D}/attention")).StatusCode);
    }

    private static TransponderBatteryWarning Warning(RidingSession session) => new()
    {
        Id = Guid.NewGuid(), SessionId = session.Id, TransponderId = session.TransponderId, UserId = Guid.NewGuid(),
        FacilityId = session.FacilityId, SessionStartUtc = session.TimeStart, SessionEndUtc = session.TimeEnd,
        Passings = 10, PoorPassings = 8, LowBatteryPassings = 8, DetectedAtUtc = session.TimeEnd
    };

    [Fact]
    public async Task OnlyTimingOrFacilityPermissionsOnTheFacilityReadActivity()
    {
        await using var host = await Host(postgres: false);
        using (var manager = Client(host, AccessPermissions.FacilityManage, Facility))
        {
            Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(Url(Facility))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(Url(Facility, "/heatmap"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(Url(PublicStatisticsTestHost.OtherFacility))).StatusCode);
        }
        using (var displays = Client(host, AccessPermissions.DisplaysManage, Facility))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await displays.GetAsync(Url(Facility))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await displays.GetAsync(Url(Facility, "/heatmap"))).StatusCode);
        }
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url(Facility))).StatusCode);
    }

    [Theory]
    [InlineData("?bucket=month")]
    [InlineData("?bucket=hour&count=169")]
    [InlineData("?bucket=day&count=0")]
    [InlineData("?bucket=week&count=61")]
    [InlineData("?timeZone=Central%20European%20Standard%20Time")]
    [InlineData("/heatmap?weeks=0")]
    [InlineData("/heatmap?weeks=27")]
    [InlineData("/heatmap?timeZone=Nowhere/Land")]
    [InlineData("?bucket=day&from=2026-11-01T00:00:00Z")]
    [InlineData("?bucket=day&from=2026-11-02T00:00:00Z&to=2026-11-01T00:00:00Z")]
    [InlineData("?bucket=day&from=2025-11-01T00:00:00Z&to=2026-11-01T00:00:00Z")]
    [InlineData("/heatmap?from=2026-11-01T00:00:00Z&to=2026-11-01T00:00:00Z")]
    [InlineData("/heatmap?from=2025-01-01T00:00:00Z&to=2026-11-01T00:00:00Z")]
    [InlineData("/heatmap?bucket=day")]
    [InlineData("/heatmap?bucket=month&count=3")]
    public async Task RejectsInvalidBucketsCountsWeeksAndZones(string query)
    {
        await using var host = await Host(postgres: false);
        using var client = Client(host, AccessPermissions.TimingView, Facility);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(Facility, query))).StatusCode);
    }

    private static Task<PublicStatisticsTestHost> Host(bool postgres) =>
        PublicStatisticsTestHost.CreateAsync(postgres, services => services.AddSingleton<TimeProvider>(new FixedTime(Now)));

    private static HttpClient Client(PublicStatisticsTestHost host, string permission, Guid facility)
    {
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.Parse("30000000-0000-0000-0000-000000000003").ToString());
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"{permission}|{AccessObjectTypes.Facility}|{facility:D}");
        return client;
    }

    private static RidingSession Session(Guid? profile, Guid? transponder, DateTimeOffset start, DateTimeOffset end,
        double metres, TimeSpan moving, Guid? facility = null) => new()
    {
        Id = Guid.NewGuid(), TransponderId = transponder ?? Guid.NewGuid(), FacilityId = facility ?? Facility,
        StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(),
        TimeStart = start.UtcDateTime, TimeEnd = end.UtcDateTime, DistanceMetres = metres, MovingTime = moving,
        PassingCount = 10, StatsProfileUserId = profile
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
