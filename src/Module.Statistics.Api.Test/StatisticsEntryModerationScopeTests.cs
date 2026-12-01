using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Phase 2: entries.moderate on one facility (api/access-contract.md "Facility scope (phase 2)").</summary>
public sealed partial class StatisticsManualInvalidationTests
{
    private static HttpClient Moderator(PublicStatisticsTestHost host, Guid facilityId)
    {
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.Parse("30000000-0000-0000-0000-000000000002").ToString());
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"{AccessPermissions.EntriesModerate}|{AccessObjectTypes.Facility}|{facilityId:D}");
        return client;
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task FacilityModerator_SeesAndModeratesOnlyItsFacilityAndNotPrivateRiderNames()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var config = Config();
        var visible = Entry(config, 1);
        var hidden = Entry(config, 2);
        hidden.StatsProfile = new() { UserId = Guid.NewGuid(), ProfileName = "Private rider name", IsPublic = false };
        var elsewhere = Entry(config, 3);
        elsewhere.Facility = new() { Id = PublicStatisticsTestHost.OtherFacility };
        await host.SeedAsync(visible, hidden, elsewhere);

        using var moderator = Moderator(host, PublicStatisticsTestHost.Facility);
        var page = await Page(moderator);
        Assert.Equal([visible.Id, hidden.Id], page.Items.Select(row => row.Id).Order());
        var publicRow = page.Items.Single(row => row.Id == visible.Id);
        Assert.Equal(("Rider", false), (publicRow.ProfileName, publicRow.RiderHidden));
        Assert.NotNull(publicRow.StatsProfileUserId);
        var privateRow = page.Items.Single(row => row.Id == hidden.Id);
        Assert.Equal((null, null, true), (privateRow.ProfileName, privateRow.StatsProfileUserId, privateRow.RiderHidden));
        Assert.Empty((await Page(moderator, $"facilityId={PublicStatisticsTestHost.OtherFacility}")).Items);

        // Platform moderators see every facility and private riders' names (decision 2).
        using var admin = Admin(host);
        var all = await Page(admin);
        Assert.Equal(3, all.Items.Count);
        var unmasked = all.Items.Single(row => row.Id == hidden.Id);
        Assert.Equal(("Private rider name", false), (unmasked.ProfileName, unmasked.RiderHidden));

        Assert.Equal(HttpStatusCode.Forbidden, (await moderator.PutAsJsonAsync(Url(elsewhere.Id),
            new StatisticsEntryManualInvalidationRequest(true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await moderator.GetAsync($"{Root}/{elsewhere.Id:D}/samples")).StatusCode);
        Assert.True((await Page(admin)).Items.Single(row => row.Id == elsewhere.Id).IsValid);

        var marked = await Set(moderator, hidden.Id, true, "Loop fault");
        Assert.True(marked.IsManuallyInvalidated);
        Assert.Equal((null, true), (marked.ProfileName, marked.RiderHidden));
        Assert.Equal(HttpStatusCode.OK, (await moderator.GetAsync($"{Root}/{visible.Id:D}/samples")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await moderator.GetAsync($"{Root}/{Guid.NewGuid():D}/samples")).StatusCode);
    }

    [Fact]
    public async Task OtherFacilityPermissions_DoNotOpenEntryModeration()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"{AccessPermissions.DisplaysManage}|{AccessObjectTypes.Facility}|{PublicStatisticsTestHost.Facility:D}");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Root)).StatusCode);
    }
}
