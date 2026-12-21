using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;
using Assert = Xunit.Assert;
using VeloTime.TestSupport;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>A Timing API host on a disposable PostgreSQL database (the CI outbox server), for raw-SQL reads.</summary>
public sealed class PostgreSqlTimingApiFactory : TimingApiFactory
{
    protected override string? PostgresAdminConnectionString => IntegrationEnvironment.Get("VELOTIME_TEST_OUTBOX_POSTGRES");
}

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
        // All history rewrites B's time as well.
        var allHistory = new SaveInstallationRequest(FacilityA, "agent-history", "MyLaps_X2", "", FacilityAppliesToAllHistory: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/timing/admin/installations/{installation}", allHistory)).StatusCode);
        using var both = Client((AccessPermissions.TimingManage, FacilityA), (AccessPermissions.TimingManage, FacilityB));
        Assert.Equal(HttpStatusCode.OK, (await both.PutAsJsonAsync($"/api/timing/admin/installations/{installation}", allHistory)).StatusCode);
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
        Assert.Equal(FacilityA, overview.Installations[0].FacilityId);
        // facilityId narrows to one facility; one the caller may not view lists nothing.
        var onlyA = await viewer.GetFromJsonAsync<LoopHealthOverview>($"/api/timing/admin/loop-health?facilityId={FacilityA}");
        Assert.Equal([atA], onlyA!.Installations.Select(i => i.InstallationId));
        var onlyB = await viewer.GetFromJsonAsync<LoopHealthOverview>($"/api/timing/admin/loop-health?facilityId={FacilityB}");
        Assert.Empty(onlyB!.Installations);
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

    [Fact]
    public async Task EntryPassings_NeedTheFacilityOfEveryPassingAtItsTime()
    {
        var (installation, point) = await SeedInstallationAsync("agent-passings", FacilityA);
        var moved = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var transponder = new MylapsProChipTransponder { Id = Guid.NewGuid(), SystemId = "106187730" };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // History: B until `moved`, then A.
            var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            var assignment = storage.Set<InstallationFacilityAssignment>().Single(a => a.InstallationId == installation);
            storage.Remove(assignment);
            storage.AddRange(
                new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation, FacilityId = FacilityB, ValidToUtc = moved },
                new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation, FacilityId = FacilityA, ValidFromUtc = moved });
            storage.Add(transponder);
            foreach (var time in new[] { moved.AddHours(-1), moved.AddHours(1) })
                storage.Add(new Passing
                {
                    SourcePassingId = Guid.NewGuid(), InstallationId = installation, TimingPointId = point, TransponderId = transponder.Id, Time = time
                });
            await storage.SaveChangesAsync();
        }
        string Url(DateTime from, DateTime to) =>
            $"/api/timing/passings?transponderId={transponder.Id:D}&from={from:yyyy-MM-dd'T'HH:mm:ss'Z'}&to={to:yyyy-MM-dd'T'HH:mm:ss'Z'}";
        var afterMove = Url(moved, moved.AddHours(2));
        var acrossMove = Url(moved.AddHours(-2), moved.AddHours(2));

        using var moderatorA = Client((AccessPermissions.EntriesModerate, FacilityA));
        var passings = await moderatorA.GetFromJsonAsync<TransponderPassingsDTO>(afterMove);
        Assert.Equal(FacilityA, Assert.Single(passings!.Passings).FacilityId);
        // The earlier passing was B's at its time.
        Assert.Equal(HttpStatusCode.Forbidden, (await moderatorA.GetAsync(acrossMove)).StatusCode);

        using var viewerA = Client((AccessPermissions.TranspondersView, FacilityA));
        Assert.Equal(HttpStatusCode.OK, (await viewerA.GetAsync(afterMove)).StatusCode);
        using var both = Client((AccessPermissions.EntriesModerate, FacilityA), (AccessPermissions.TranspondersView, FacilityB));
        Assert.Equal(2, (await both.GetFromJsonAsync<TransponderPassingsDTO>(acrossMove))!.Passings.Count);

        using var moderatorB = Client((AccessPermissions.EntriesModerate, FacilityB));
        Assert.Equal(HttpStatusCode.Forbidden, (await moderatorB.GetAsync(afterMove)).StatusCode);
        // Other facility grants do not open passings.
        using var timingManager = Client((AccessPermissions.TimingManage, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await timingManager.GetAsync(afterMove)).StatusCode);

        using var platform = factory.CreateClient(); // timing-admin: transponders.view on the platform
        Assert.Equal(2, (await platform.GetFromJsonAsync<TransponderPassingsDTO>(acrossMove))!.Passings.Count);
    }

    [Fact]
    public async Task TranspondersSeen_ChecksTheFacilityAndTheDays()
    {
        using var other = Client((AccessPermissions.TranspondersView, FacilityB));
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/timing/facilities/{FacilityA}/transponders-seen")).StatusCode);
        using var timingOnly = Client((AccessPermissions.TimingManage, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await timingOnly.GetAsync($"/api/timing/facilities/{FacilityA}/transponders-seen")).StatusCode);
        using var viewer = Client((AccessPermissions.TranspondersView, FacilityA));
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/timing/facilities/{FacilityA}/transponders-seen?days=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/timing/facilities/{FacilityA}/transponders-seen?days=31")).StatusCode);
    }
}

/// <summary>"Transponders seen here" runs one grouped PostgreSQL query, so these tests need the real server.</summary>
public sealed class TranspondersSeenPostgreSqlTests(PostgreSqlTimingApiFactory factory) : IClassFixture<PostgreSqlTimingApiFactory>, IAsyncLifetime
{
    private static readonly Guid FacilityA = FacilityScopeFixtures.FacilityA;
    private static readonly Guid FacilityB = FacilityScopeFixtures.FacilityB;

    public Task InitializeAsync() =>
        IntegrationEnvironment.IsMissing("VELOTIME_TEST_OUTBOX_POSTGRES") ? Task.CompletedTask : factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private HttpClient Client(params (string Permission, Guid Facility)[] grants) => FacilityScopeFixtures.Client(factory, grants);

    private Task<(Guid Installation, Guid Point)> SeedInstallationAsync(string agentId, Guid? facility) =>
        FacilityScopeFixtures.SeedInstallationAsync(factory, agentId, facility);

    [PostgreSqlOutboxFact]
    public async Task TranspondersSeen_ListsPassingsAtTheFacilityInTheWindow()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        factory.Clock.UtcNow = now;
        var moved = now.AddDays(-3);
        var (installation, point) = await SeedInstallationAsync("agent-seen", FacilityA);
        var (atB, pointB) = await SeedInstallationAsync("agent-elsewhere", FacilityB);
        var owner = Guid.NewGuid();
        var recent = new MylapsProChipTransponder { Id = Guid.NewGuid(), SystemId = "106187718" };
        var older = new MylapsProChipTransponder { Id = Guid.NewGuid(), SystemId = "106187719" };
        var outside = new MylapsProChipTransponder { Id = Guid.NewGuid(), SystemId = "106187720" };
        var elsewhere = new MylapsProChipTransponder { Id = Guid.NewGuid(), SystemId = "106187721" };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            // The installation served B before `moved`, so its earlier passings are not A's.
            var assignment = storage.Set<InstallationFacilityAssignment>().Single(a => a.InstallationId == installation);
            storage.Remove(assignment);
            storage.AddRange(
                new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation, FacilityId = FacilityB, ValidToUtc = moved },
                new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation, FacilityId = FacilityA, ValidFromUtc = moved });
            storage.AddRange(recent, older, outside, elsewhere);
            recent.Owners.Add(new TransponderOwner { TransponderId = recent.Id, OwnerId = owner, OwnedFrom = now.AddDays(-2) });
            Passing At(Transponder t, DateTime time, Guid installationId, Guid pointId, double? strength = null, int? hits = null, bool lowHits = false) => new()
            {
                SourcePassingId = Guid.NewGuid(), InstallationId = installationId, TimingPointId = pointId, TransponderId = t.Id, Time = time,
                Strength = strength, Hits = hits, LowHits = lowHits
            };
            storage.AddRange(
                At(recent, now.AddHours(-1), installation, point, 120, 40),
                At(recent, now.AddHours(-30), installation, point, 80, 20, lowHits: true),
                At(older, now.AddDays(-2), installation, point),
                At(outside, now.AddDays(-4), installation, point, 100, 30), // before the move: B's
                At(recent, now.AddDays(-5), installation, point, 100, 30),  // before the move: B's
                At(elsewhere, now.AddHours(-2), atB, pointB, 90, 25));
            await storage.SaveChangesAsync();
        }

        using var viewer = Client((AccessPermissions.TranspondersView, FacilityA));
        using var response = await viewer.GetAsync($"/api/timing/facilities/{FacilityA}/transponders-seen");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var seen = (await response.Content.ReadFromJsonAsync<List<TransponderSeenDTO>>())!;
        Assert.Equal([recent.Id, older.Id], seen.Select(s => s.TransponderId));
        var first = seen[0];
        Assert.Equal("MylapsProChip", first.TransponderType);
        Assert.Equal("106187718", first.SystemId);
        Assert.Equal(recent.DisplayCode, first.DisplayCode);
        Assert.Equal(new DateTimeOffset(now.AddHours(-1)), first.LastSeenUtc);
        Assert.Equal(2, first.Passings);
        Assert.Equal(1, first.LowHitsPassings);
        Assert.Equal(0, first.LowStrengthPassings);
        Assert.Equal(120, first.LastStrength);
        Assert.Equal(100, first.AverageStrength);
        Assert.Equal(40, first.LastHits);
        Assert.Equal(30, first.AverageHits);
        Assert.Equal(owner, first.OwnerUserId);
        Assert.Null(seen[1].OwnerUserId);
        Assert.Null(seen[1].LastStrength);
        Assert.Null(seen[1].AverageHits);

        // A one-day window keeps only the last day's passings.
        var lastDay = (await viewer.GetFromJsonAsync<List<TransponderSeenDTO>>($"/api/timing/facilities/{FacilityA}/transponders-seen?days=1"))!;
        Assert.Equal(1, Assert.Single(lastDay).Passings);

        // B sees its own installation and A's pre-move history, not A's.
        using var atBViewer = Client((AccessPermissions.TranspondersView, FacilityB));
        var bSeen = (await atBViewer.GetFromJsonAsync<List<TransponderSeenDTO>>($"/api/timing/facilities/{FacilityB}/transponders-seen"))!;
        Assert.Equal([elsewhere.Id, outside.Id, recent.Id], bSeen.Select(s => s.TransponderId));
        Assert.Equal(1, bSeen.Single(s => s.TransponderId == recent.Id).Passings);
    }
}
