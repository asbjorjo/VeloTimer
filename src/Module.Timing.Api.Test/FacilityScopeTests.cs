using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;
using Assert = Xunit.Assert;

namespace VeloTime.Module.Timing.Api.Test;

internal static class FacilityScopeFixtures
{
    public static readonly Guid FacilityA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid FacilityB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    /// <summary>A caller with no platform permissions and the given facility-scoped grants.</summary>
    public static HttpClient Client(TimingApiFactory factory, params (string Permission, Guid Facility)[] grants)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        foreach (var (permission, facility) in grants)
            client.DefaultRequestHeaders.Add("X-Test-Grant", $"{permission}|{facility:D}");
        return client;
    }

    /// <summary>Seeds an installation with one timing point, assigned to <paramref name="facility"/> for its whole history (null: unassigned).</summary>
    public static async Task<(Guid Installation, Guid Point)> SeedInstallationAsync(TimingApiFactory factory, string agentId, Guid? facility)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
        var installation = new Installation { Id = Guid.NewGuid(), AgentId = agentId, Facility = facility ?? Guid.Empty, TimingSystem = TimingSystem.MyLaps_X2 };
        var point = new TimingPoint { Id = Guid.NewGuid(), InstallationId = installation.Id, Installation = installation, SystemId = "loop-1", Description = "" };
        installation.TimingPoints.Add(point);
        storage.Add(installation);
        if (facility is { } id)
            storage.Add(new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation.Id, FacilityId = id });
        await storage.SaveChangesAsync();
        return (installation.Id, point.Id);
    }
}

/// <summary>Facility-scoped grants on Timing (api/access-contract.md "Facility scope (phase 2)").</summary>
public sealed class FacilityScopeTests(TimingApiFactory factory) : IClassFixture<TimingApiFactory>, IAsyncLifetime
{
    private static readonly Guid FacilityA = FacilityScopeFixtures.FacilityA;
    private static readonly Guid FacilityB = FacilityScopeFixtures.FacilityB;

    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private HttpClient Client(params (string Permission, Guid Facility)[] grants) => FacilityScopeFixtures.Client(factory, grants);

    private Task<(Guid Installation, Guid Point)> SeedInstallationAsync(string agentId, Guid? facility) =>
        FacilityScopeFixtures.SeedInstallationAsync(factory, agentId, facility);

    [Fact]
    public async Task FacilityTimingManager_ManagesItsFacilityOnly()
    {
        var (atA, _) = await SeedInstallationAsync("agent-a", FacilityA);
        var (atB, _) = await SeedInstallationAsync("agent-b", FacilityB);
        using var client = Client((AccessPermissions.TimingManage, FacilityA));

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{atA}",
            new SaveInstallationRequest(FacilityA, "agent-a", "MyLaps_X2", "Renamed"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/timing/admin/installations/{atA}/points",
            new SaveTimingPointRequest("loop-2", "Second"))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{atB}",
            new SaveInstallationRequest(FacilityB, "agent-b", "MyLaps_X2", "Renamed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/timing/admin/installations/{atB}/points",
            new SaveTimingPointRequest("loop-2", "Second"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/timing/admin/installations/{atB}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/timing/admin/installations/{atB}/passing-replays")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/timing/admin/installations/{atA}/passing-replays")).StatusCode);

        // Moving an installation needs the permission on both the old and the new facility.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{atA}",
            new SaveInstallationRequest(FacilityB, "agent-a", "MyLaps_X2", "Moved"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{atA}",
            new SaveInstallationRequest(null, "agent-a", "MyLaps_X2", "Unassigned"))).StatusCode);
        using var both = Client((AccessPermissions.TimingManage, FacilityA), (AccessPermissions.TimingManage, FacilityB));
        Assert.Equal(HttpStatusCode.OK, (await both.PutAsJsonAsync($"/api/timing/admin/installations/{atA}",
            new SaveInstallationRequest(FacilityB, "agent-a", "MyLaps_X2", "Moved"))).StatusCode);
        // Now at B, so the A-only manager has lost it.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/timing/admin/installations/{atA}/points",
            new SaveTimingPointRequest("loop-3", "Third"))).StatusCode);
    }

    [Fact]
    public async Task BackDatedMoveNeedsEveryFacilityItRewrites()
    {
        var (installation, _) = await SeedInstallationAsync("agent-history", FacilityB);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // History: B until 2026-06-01, then A.
            var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            var split = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            var old = storage.Set<InstallationFacilityAssignment>().Single(a => a.InstallationId == installation);
            old.ValidToUtc = split;
            storage.Add(new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation, FacilityId = FacilityA, ValidFromUtc = split });
            storage.Set<Installation>().Single(i => i.Id == installation).Facility = FacilityA;
            await storage.SaveChangesAsync();
        }
        using var client = Client((AccessPermissions.TimingManage, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{installation}",
            new SaveInstallationRequest(FacilityA, "agent-history", "MyLaps_X2", "", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{installation}",
            new SaveInstallationRequest(FacilityA, "agent-history", "MyLaps_X2", "", new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)))).StatusCode);
    }

    [Fact]
    public async Task UnassignedInstallationsAndCreatingOnesNeedThePlatform()
    {
        var (unassigned, _) = await SeedInstallationAsync("agent-free", null);
        using var client = Client((AccessPermissions.TimingManage, FacilityA));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{unassigned}",
            new SaveInstallationRequest(FacilityA, "agent-free", "MyLaps_X2", "Claimed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/timing/admin/installations/{unassigned}/points",
            new SaveTimingPointRequest("loop-2", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/timing/admin/installations",
            new SaveInstallationRequest(FacilityA, "agent-new", "MyLaps_X2", "New"))).StatusCode);

        using var platform = factory.CreateClient(); // timing-admin: timing.manage on the platform
        Assert.Equal(HttpStatusCode.OK, (await platform.PutAsJsonAsync($"/api/timing/admin/installations/{unassigned}",
            new SaveInstallationRequest(FacilityA, "agent-free", "MyLaps_X2", "Claimed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await platform.PostAsJsonAsync("/api/timing/admin/installations",
            new SaveInstallationRequest(FacilityA, "agent-new", "MyLaps_X2", "New"))).StatusCode);
    }

    [Fact]
    public async Task ManagedInstallationList_IsFilteredByFacility()
    {
        var (atA, _) = await SeedInstallationAsync("agent-a", FacilityA);
        await SeedInstallationAsync("agent-b", FacilityB);
        await SeedInstallationAsync("agent-free", null);

        using var viewer = Client((AccessPermissions.TimingView, FacilityA));
        var listed = await viewer.GetFromJsonAsync<List<InstallationDTO>>("/api/timing/admin/installations");
        Assert.Equal([atA], listed!.Select(i => i.Id));

        using var platform = factory.CreateClient();
        Assert.Equal(3, (await platform.GetFromJsonAsync<List<InstallationDTO>>("/api/timing/admin/installations"))!.Count);

        using var displays = Client((AccessPermissions.DisplaysManage, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await displays.GetAsync("/api/timing/admin/installations")).StatusCode);
    }

    [Fact]
    public async Task TimingViewer_ReadsLoopHealthAtItsFacilityButCannotEdit()
    {
        var (atA, _) = await SeedInstallationAsync("agent-a", FacilityA);
        var (atB, _) = await SeedInstallationAsync("agent-b", FacilityB);
        await SeedInstallationAsync("agent-free", null);
        using var viewer = Client((AccessPermissions.TimingView, FacilityA));

        var overview = await viewer.GetFromJsonAsync<LoopHealthOverview>("/api/timing/admin/loop-health");
        Assert.Equal([atA], overview!.Installations.Select(i => i.InstallationId));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/timing/admin/installations/{atB}/loop-health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/timing/admin/installations/{atB}/loop-health/transponders")).StatusCode);
        // The object check passes at A; the bad bucket is the handler's 400, so no PostgreSQL is needed here.
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/timing/admin/installations/{atA}/loop-health?bucket=2m")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/timing/admin/installations/{atA}",
            new SaveInstallationRequest(FacilityA, "agent-a", "MyLaps_X2", "Renamed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/timing/admin/installations/{atA}/points",
            new SaveTimingPointRequest("loop-2", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/timing/admin/installations/{atA}/capabilities/refresh", null)).StatusCode);

        // Platform-only areas stay closed to facility grants.
        using var admin = Client((AccessPermissions.TimingManage, FacilityA), (AccessPermissions.TranspondersView, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/timing/transponders")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/timing/rejected-passings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"/api/timing/ownerships/{Guid.NewGuid()}")).StatusCode);
    }
}
