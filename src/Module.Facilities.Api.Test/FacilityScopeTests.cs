using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Facilities.Api.Test;

/// <summary>Phase 2 facility scope (api/access-contract.md "Facility scope (phase 2)").</summary>
public sealed class FacilityScopeTests(FacilitiesApiFactory factory) : IClassFixture<FacilitiesApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private HttpClient Granted(string permission, Guid facilityId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"{permission}|{AccessObjectTypes.Facility}|{facilityId:D}");
        return client;
    }

    private static async Task<FacilityDTO> CreateFacility(HttpClient client, string name) =>
        (await (await client.PostAsJsonAsync("/api/facilities/facility", new SaveFacilityRequest(name, "Europe/Oslo"))).Content.ReadFromJsonAsync<FacilityDTO>())!;

    private static SaveCourseLayoutRequest Layout(out SaveCoursePointRequest start)
    {
        start = new SaveCoursePointRequest(Guid.NewGuid(), "Start");
        var finish = new SaveCoursePointRequest(Guid.NewGuid(), "Finish");
        return new SaveCourseLayoutRequest([start, finish], [new(Guid.NewGuid(), start.Id, finish.Id, 250)]);
    }

    [TimingAssociationPostgresFact]
    public async Task FacilityManageGrant_AllowsItsFacilityOnly()
    {
        using var platform = factory.CreateClient();
        var own = await CreateFacility(platform, "Own track");
        var other = await CreateFacility(platform, "Other track");
        var otherLayout = Layout(out var otherStart);
        Assert.Equal(HttpStatusCode.Created, (await platform.PostAsJsonAsync($"/api/facilities/facility/{other.Id}/layouts", otherLayout)).StatusCode);

        using var admin = Granted(AccessPermissions.FacilityManage, own.Id);
        // Creating and deleting facilities stay platform-only.
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/facilities/facility", new SaveFacilityRequest("New", "Europe/Oslo"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.DeleteAsync($"/api/facilities/facility/{own.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/facilities/facility/{own.Id}", new SaveFacilityRequest("Renamed", "Europe/Oslo"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync($"/api/facilities/facility/{other.Id}", new SaveFacilityRequest("Taken", "Europe/Oslo"))).StatusCode);
        Assert.Equal("Other track", (await platform.GetFromJsonAsync<FacilityDTO>($"/api/facilities/facility/{other.Id}"))!.Name);

        var ownLayout = Layout(out var ownStart);
        var created = await admin.PostAsJsonAsync($"/api/facilities/facility/{own.Id}/layouts", ownLayout);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var layout = (await created.Content.ReadFromJsonAsync<CourseLayoutDTO>())!;
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/facilities/facility/{own.Id}/layouts/{layout.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/facilities/facility/{other.Id}/layouts", Layout(out _))).StatusCode);
        var otherLayouts = await platform.GetFromJsonAsync<List<CourseLayoutDTO>>($"/api/facilities/facility/{other.Id}/layouts");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.DeleteAsync($"/api/facilities/facility/{other.Id}/layouts/{otherLayouts![0].Id}")).StatusCode);

        // Timing links follow the coursepoint's facility.
        factory.References.FacilityId = own.Id;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/facilities/coursepoint/{ownStart.Id}/timing-link",
            new SetCoursePointTimingLinkRequest(Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/facilities/coursepoint/{ownStart.Id}/timing-associations")).StatusCode);
        factory.References.FacilityId = other.Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync($"/api/facilities/coursepoint/{otherStart.Id}/timing-link",
            new SetCoursePointTimingLinkRequest(Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"/api/facilities/coursepoint/{otherStart.Id}/timing-associations")).StatusCode);
        // A coursepoint in no layout has no facility: platform only.
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"/api/facilities/coursepoint/{Guid.NewGuid()}/timing-associations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync($"/api/facilities/coursepoint/{Guid.NewGuid()}/timing-associations")).StatusCode);
    }

    [TimingAssociationPostgresFact]
    public async Task TimingManageGrant_LinksTimingAtItsFacilityButCannotEditLayouts()
    {
        using var platform = factory.CreateClient();
        var own = await CreateFacility(platform, "Own track");
        var other = await CreateFacility(platform, "Other track");
        var ownLayout = Layout(out var ownStart);
        var otherLayout = Layout(out var otherStart);
        Assert.Equal(HttpStatusCode.Created, (await platform.PostAsJsonAsync($"/api/facilities/facility/{own.Id}/layouts", ownLayout)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await platform.PostAsJsonAsync($"/api/facilities/facility/{other.Id}/layouts", otherLayout)).StatusCode);

        using var timing = Granted(AccessPermissions.TimingManage, own.Id);
        factory.References.FacilityId = own.Id;
        Assert.Equal(HttpStatusCode.OK, (await timing.PutAsJsonAsync($"/api/facilities/coursepoint/{ownStart.Id}/timing-link",
            new SetCoursePointTimingLinkRequest(Guid.NewGuid()))).StatusCode);
        factory.References.FacilityId = other.Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await timing.PutAsJsonAsync($"/api/facilities/coursepoint/{otherStart.Id}/timing-link",
            new SetCoursePointTimingLinkRequest(Guid.NewGuid()))).StatusCode);
        // timing.manage does not open Facilities.Admin.
        Assert.Equal(HttpStatusCode.Forbidden, (await timing.PutAsJsonAsync($"/api/facilities/facility/{own.Id}", new SaveFacilityRequest("Renamed", "Europe/Oslo"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await timing.PostAsJsonAsync($"/api/facilities/facility/{own.Id}/layouts", Layout(out _))).StatusCode);
    }
}
