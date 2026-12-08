using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Today (the front page) polls best results and activity over a window running up to now; those answers are reused
/// for Statistics:PublicLiveTotalsCacheSeconds, like the lap totals beside them, while closed windows stay live.
/// </summary>
public sealed class FrontPageCacheTests
{
    private static readonly Guid Facility = Guid.Parse("10000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task BestResults_OpenWindowIsReusedWhileClosedWindowStaysLive()
    {
        await using var factory = new StatisticsApiFactory { PublicLeaderboardCacheSeconds = 300 };
        await factory.InitializeDatabaseAsync();
        var now = DateTime.UtcNow;
        var item = new StatisticsItem { Id = Guid.NewGuid(), Name = "Lap", Distance = 250 };
        var rider = new StatsProfile { UserId = Guid.NewGuid(), ProfileName = "Rider", IsPublic = true };
        await Seed(factory, Entry(item, rider, 30, now.AddMinutes(-10)));
        using var client = Anonymous(factory);
        var open = $"from={Escape(now.AddHours(-1))}";
        var closed = open + $"&to={Escape(now.AddHours(1))}";
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Single(await Best(client, open)).Duration);
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Single(await Best(client, $"{open}&facilityId={Facility}")).Duration);
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Single(await Best(client, closed)).Duration);

        await Seed(factory, Entry(item, rider, 20, now.AddMinutes(-5)));

        var reused = Assert.Single(await Best(client, open));
        Assert.Equal(TimeSpan.FromSeconds(30), reused.Duration);
        Assert.Equal("Rider", reused.ProfileName);
        Assert.Equal(Facility, reused.FacilityId);
        Assert.Equal(30, reused.Speed, 6);
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Single(await Best(client, $"{open}&facilityId={Facility}")).Duration);
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single(await Best(client, closed)).Duration);
        // Another window start is its own entry.
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single(await Best(client, $"from={Escape(now.AddHours(-2))}")).Duration);
    }

    [Fact]
    public async Task Activity_OpenWindowIsReusedWhileClosedWindowStaysLive()
    {
        await using var factory = new StatisticsApiFactory { PublicLeaderboardCacheSeconds = 300 };
        await factory.InitializeDatabaseAsync();
        var now = DateTimeOffset.UtcNow;
        var rider = new StatsProfile { UserId = Guid.NewGuid(), ProfileName = "Rider", IsPublic = true };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(rider);
            storage.Add(Session(rider, now.AddMinutes(-40), now.AddMinutes(-30), 5_000));
            await storage.SaveChangesAsync();
        }
        using var client = Anonymous(factory);
        var open = $"from={Escape(now.AddHours(-1))}";
        var closed = open + $"&to={Escape(now.AddHours(1))}";
        var first = await Activity(client, open);
        Assert.Equal((1, 1, 0, 5_000d), (first.Sessions, first.Riders, first.ActiveNow, first.DistanceMetres));
        Assert.Equal(1, (await Activity(client, $"{open}&facilityId={Facility}")).Sessions);
        Assert.Equal(1, (await Activity(client, closed)).Sessions);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(Session(rider, now.AddMinutes(-5), now, 3_000));
            await storage.SaveChangesAsync();
        }

        var reused = await Activity(client, open);
        Assert.Equal((1, 0, 5_000d, first.AsOfUtc), (reused.Sessions, reused.ActiveNow, reused.DistanceMetres, reused.AsOfUtc));
        Assert.Equal(TimeSpan.FromMinutes(2), reused.ActiveWindow);
        Assert.Equal(1, (await Activity(client, $"{open}&facilityId={Facility}")).Sessions);
        Assert.Equal(2, (await Activity(client, closed)).Sessions);
        // The sport is part of the all-facility key.
        Assert.Equal(2, (await Activity(client, open + "&sport=TrackCycling")).Sessions);
    }

    private static HttpClient Anonymous(StatisticsApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        return client;
    }

    private static async Task<List<BestStatisticsResultDTO>> Best(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<List<BestStatisticsResultDTO>>("/api/statistics/best-results?" + query))!;

    private static async Task<ActivitySummaryDTO> Activity(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<ActivitySummaryDTO>("/api/statistics/activity?" + query))!;

    private static string Escape(DateTimeOffset value) => Uri.EscapeDataString(value.ToString("O"));

    private static async Task Seed(StatisticsApiFactory factory, StatisticsEntry entry)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        if (storage.Set<StatisticsItem>().Any(item => item.Id == entry.StatisticsItem.Id)) storage.Attach(entry.StatisticsItem);
        if (storage.Set<StatsProfile>().Any(profile => profile.UserId == entry.StatsProfile!.UserId)) storage.Attach(entry.StatsProfile!);
        storage.Add(entry);
        await storage.SaveChangesAsync();
    }

    private static StatisticsEntry Entry(StatisticsItem item, StatsProfile profile, double seconds, DateTime end) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = item,
        StatisticsItemConfig = new SimpleStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = item, CoursePointStart = Guid.NewGuid(), CoursePointEnd = Guid.NewGuid()
        },
        StatsProfile = profile, TransponderId = Guid.NewGuid(), Facility = new() { Id = Facility },
        TimeStart = end.AddSeconds(-seconds), TimeEnd = end,
        Duration = TimeSpan.FromSeconds(seconds), Speed = item.Distance / seconds
    };

    private static RidingSession Session(StatsProfile profile, DateTimeOffset start, DateTimeOffset end, double metres) => new()
    {
        Id = Guid.NewGuid(), TransponderId = Guid.NewGuid(), FacilityId = Facility,
        StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(),
        TimeStart = start.UtcDateTime, TimeEnd = end.UtcDateTime, DistanceMetres = metres, PassingCount = 10,
        StatsProfileUserId = profile.UserId
    };
}
