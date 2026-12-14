using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Private profile names stay private on the generic profile reads (access-control phase 4): the list shows public
/// profiles plus the caller's own, a private profile by id is 404 unless the caller is its owner, their coach, a
/// platform statistics administrator or a service account, and the public-names batch never returns a private name.
/// </summary>
public sealed class StatsProfilePrivacyTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    private const string Root = "/api/statistics/profiles";
    private static readonly Guid PublicRider = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid PrivateRider = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid OtherPrivate = Guid.Parse("c0000000-0000-0000-0000-00000000000c");
    private static readonly Guid Stranger = Guid.Parse("d0000000-0000-0000-0000-00000000000d");
    private const string ServiceAccount = "service-account-velotime.statistics.processor";

    public async Task InitializeAsync()
    {
        await factory.InitializeDatabaseAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        storage.AddRange(
            new StatsProfile { UserId = PublicRider, ProfileName = "Open Rider", IsPublic = true },
            new StatsProfile { UserId = PrivateRider, ProfileName = "Hidden Rider", IsPublic = false },
            new StatsProfile { UserId = OtherPrivate, ProfileName = "Other Hidden", IsPublic = false });
        await storage.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task List_ShowsPublicProfilesAndTheCallersOwn()
    {
        Assert.Equal([PublicRider], await ListAsync(Client(Stranger)));
        Assert.Equal([PublicRider, PrivateRider], await ListAsync(Client(PrivateRider)));
        Assert.Equal([PublicRider], await ListAsync(Client(null)));
        // A coach sees the rider's private profile by id, not in the list.
        Assert.Equal([PublicRider], await ListAsync(Coach(PrivateRider)));
        // Facility-scoped grants and other platform permissions do not open private profiles.
        var facilityAdmin = Client(Stranger);
        facilityAdmin.DefaultRequestHeaders.Add("X-Test-Grant", $"statistics.definitions.manage|facility|{Guid.NewGuid():D}");
        facilityAdmin.DefaultRequestHeaders.Add("X-Test-Role", "timing-admin");
        Assert.Equal([PublicRider], await ListAsync(facilityAdmin));
    }

    [Theory]
    [InlineData("statistics-admin", null)]
    [InlineData("velotime-admin", null)]
    [InlineData(null, ServiceAccount)]
    public async Task List_ShowsEveryProfileToPlatformStatisticsAdministratorsAndServiceAccounts(string? role, string? username)
    {
        var client = Client(Stranger);
        if (role is not null) client.DefaultRequestHeaders.Add("X-Test-Role", role);
        if (username is not null) client.DefaultRequestHeaders.Add("X-Test-Username", username);
        Assert.Equal(new[] { PublicRider, PrivateRider, OtherPrivate }.Order(), await ListAsync(client));
    }

    [Fact]
    public async Task GetById_HidesPrivateProfilesFromEveryoneButOwnerCoachAndAdministrators()
    {
        using var stranger = Client(Stranger);
        Assert.Equal(new StatsProfileResponse(PublicRider, "Open Rider", true),
            await stranger.GetFromJsonAsync<StatsProfileResponse>($"{Root}/{PublicRider}"));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{Root}/{PrivateRider}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{Root}/{Guid.NewGuid()}")).StatusCode);

        using var noSubject = Client(null);
        using var platformGrant = Client(Stranger);
        platformGrant.DefaultRequestHeaders.Add("X-Test-Grant", "rider.view|platform|");
        using var otherCoach = Coach(OtherPrivate);
        using var facilityAdmin = Client(Stranger);
        facilityAdmin.DefaultRequestHeaders.Add("X-Test-Role", "facilities-admin");
        foreach (var client in new[] { noSubject, platformGrant, otherCoach, facilityAdmin })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/{PrivateRider}")).StatusCode);

        using var owner = Client(PrivateRider);
        using var coach = Coach(PrivateRider);
        using var service = Client(Stranger);
        service.DefaultRequestHeaders.Add("X-Test-Username", ServiceAccount);
        using var statisticsAdmin = Client(Stranger);
        statisticsAdmin.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        foreach (var client in new[] { owner, coach, service, statisticsAdmin })
            Assert.Equal(new StatsProfileResponse(PrivateRider, "Hidden Rider", false),
                await client.GetFromJsonAsync<StatsProfileResponse>($"{Root}/{PrivateRider}"));
    }

    [Fact]
    public async Task PublicNames_ReturnsOnlyPublicProfilesForAnySignedInUser()
    {
        var request = new ResolvePublicProfileNamesRequest([PublicRider, PrivateRider, PublicRider, Guid.NewGuid()]);
        using var stranger = Client(Stranger);
        using var noSubject = Client(null);
        using var owner = Client(PrivateRider);
        using var admin = Client(Stranger);
        admin.DefaultRequestHeaders.Add("X-Test-Role", "velotime-admin");
        foreach (var client in new[] { stranger, noSubject, owner, admin })
        {
            var response = await client.PostAsJsonAsync($"{Root}/public-names", request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new PublicProfileNameDTO(PublicRider, "Open Rider"),
                Assert.Single((await response.Content.ReadFromJsonAsync<List<PublicProfileNameDTO>>())!));
        }
        var empty = await stranger.PostAsJsonAsync($"{Root}/public-names", new ResolvePublicProfileNamesRequest([]));
        Assert.Empty((await empty.Content.ReadFromJsonAsync<List<PublicProfileNameDTO>>())!);

        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync($"{Root}/public-names", request)).StatusCode);
    }

    [Fact]
    public async Task PublicNames_RejectsOversizedOrInvalidBatches()
    {
        using var client = Client(Stranger);
        var limit = Enumerable.Range(0, ResolvePublicProfileNamesRequest.MaxUserIds).Select(_ => Guid.NewGuid()).ToList();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"{Root}/public-names", new ResolvePublicProfileNamesRequest(limit))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{Root}/public-names",
            new ResolvePublicProfileNamesRequest([.. limit, Guid.NewGuid()]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{Root}/public-names",
            new ResolvePublicProfileNamesRequest([PublicRider, Guid.Empty]))).StatusCode);
    }

    private static async Task<List<Guid>> ListAsync(HttpClient client)
    {
        using (client)
            return (await client.GetFromJsonAsync<List<StatsProfileResponse>>(Root))!.Select(p => p.UserId).Order().ToList();
    }

    /// <summary>A client for <paramref name="subject"/>; null keeps the handler's non-GUID default subject.</summary>
    private HttpClient Client(Guid? subject)
    {
        var client = factory.CreateClient();
        if (subject is { } id) client.DefaultRequestHeaders.Add("X-Test-Subject", id.ToString());
        return client;
    }

    private HttpClient Coach(Guid rider)
    {
        var client = Client(Stranger);
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"rider.view|rider|{rider:D}");
        return client;
    }
}
