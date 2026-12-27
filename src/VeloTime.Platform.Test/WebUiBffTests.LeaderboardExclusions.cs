using System.Net;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using Contracts = VeloTime.Module.Statistics.Client;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    [Fact]
    public async Task LeaderboardExclusions_BffPassesPeriodsBothWaysAndNeverCaches()
    {
        var facility = Guid.NewGuid();
        var id = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 27, 17, 0, 0, TimeSpan.Zero);
        var stored = new Contracts.LeaderboardExclusionDTO
        {
            Id = id, FacilityId = facility, Kind = 1, Reason = "Winter Cup", StartsAtUtc = start, EndsAtUtc = start.AddHours(3),
            CreatedAtUtc = start, UpdatedAtUtc = start
        };
        static bool Sent(object? body, DateTimeOffset start) => body is Contracts.SaveLeaderboardExclusionDTO
            { Kind: 2, Reason: "Derny night" } sent && sent.StartsAtUtc == start && sent.EndsAtUtc == start.AddHours(1);
        var statistics = PlatformServiceTests.TestProxy.Create<Contracts.IStatisticsClient>((method, args) => method.Name switch
        {
            nameof(Contracts.IStatisticsClient.ListLeaderboardExclusionsAsync) when (Guid)args[0]! == facility =>
                new Contracts.LeaderboardExclusionsDTO { FacilityId = facility, Exclusions = [stored] },
            nameof(Contracts.IStatisticsClient.AddLeaderboardExclusionAsync) when (Guid)args[0]! == facility && Sent(args[1], start) => stored,
            nameof(Contracts.IStatisticsClient.ReplaceLeaderboardExclusionAsync) when (Guid)args[0]! == facility && (Guid)args[1]! == id && Sent(args[2], start) => stored,
            nameof(Contracts.IStatisticsClient.RemoveLeaderboardExclusionAsync) when (Guid)args[0]! == facility && (Guid)args[1]! == id => null,
            nameof(Contracts.IStatisticsClient.RemoveLeaderboardExclusionAsync) => throw new Contracts.ApiException("Not found", 404, "",
                new Dictionary<string, IEnumerable<string>>(), null),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(configure: services => services
            .AddSingleton(statistics).AddScoped<ILeaderboardExclusionService, LeaderboardExclusionService>());
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role=user&grant={Uri.EscapeDataString($"facility.manage|facility|{facility}")}");
        var transport = new LeaderboardExclusionHttpService(client);
        var expected = new LeaderboardExclusionDTO(id, facility, LeaderboardExclusionKind.Race, "Winter Cup", start, start.AddHours(3), start, start);
        var save = new SaveLeaderboardExclusionDTO(LeaderboardExclusionKind.Derny, "Derny night", start, start.AddHours(1));

        Assert.Equal(expected, Assert.Single(await transport.ListAsync(facility)));
        Assert.Equal(expected, await transport.AddAsync(facility, save));
        Assert.Equal(expected, await transport.ReplaceAsync(facility, id, save));
        await transport.RemoveAsync(facility, id);
        var gone = await Assert.ThrowsAsync<HttpRequestException>(() => transport.RemoveAsync(facility, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        using var response = await client.GetAsync($"api/admin/facilities/{facility}/leaderboard-exclusions");
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task LeaderboardExclusions_NeedAFacilityPermissionBeforeCallingStatistics()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<Contracts.IStatisticsClient>((_, _) => throw new InvalidOperationException("must not call upstream"));
        await using var app = await CreateAppAsync(configure: services => services
            .AddSingleton(statistics).AddScoped<ILeaderboardExclusionService, LeaderboardExclusionService>());
        var path = $"api/admin/facilities/{Guid.NewGuid()}/leaderboard-exclusions";
        using var anonymous = CreateClient(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        using var rider = CreateClient(app);
        await rider.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.GetAsync(path)).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)statistics).Calls);
    }
}
