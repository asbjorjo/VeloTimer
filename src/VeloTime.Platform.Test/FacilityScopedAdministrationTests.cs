using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using VeloTime.WebUI.Mud.Services;
using FacilitiesPage = VeloTime.WebUI.Mud.Client.Pages.Admin.Facilities;
using FacilityDTO = VeloTime.Module.Facilities.Interface.Data.FacilityDTO;
using TranspondersSeenPage = VeloTime.WebUI.Mud.Client.Pages.Admin.TranspondersSeen;
using LeaderboardExclusionsPage = VeloTime.WebUI.Mud.Client.Pages.Admin.LeaderboardExclusions;

namespace VeloTime.Platform.Test;

/// <summary>
/// Access-control phase 2 in the WebUI (api/access-contract.md "Facility scope (phase 2)"): facility-scoped admins see
/// only their facilities, and "Transponders seen here" never sends an owner's user id to the browser.
/// </summary>
public sealed class FacilityScopedAdministrationTests
{
    private static readonly Guid FacilityA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid FacilityB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid PublicOwner = Guid.Parse("0000000a-0000-0000-0000-00000000000a");
    private static readonly Guid PrivateOwner = Guid.Parse("0000000b-0000-0000-0000-00000000000b");
    private static readonly Guid ProfilelessOwner = Guid.Parse("0000000c-0000-0000-0000-00000000000c");
    private static readonly Guid FailingOwner = Guid.Parse("0000000d-0000-0000-0000-00000000000d");

    // Transponders seen here: owner composition in the BFF

    [Fact]
    public async Task TranspondersSeen_ShowsPublicProfileNamesAndMasksEveryOtherOwner()
    {
        var seenAt = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(1));
        TransponderSeenDTO Row(string code, Guid? owner) => new()
        {
            TransponderId = Guid.NewGuid(), TransponderType = "MylapsProChip", SystemId = "1061" + code, DisplayCode = "HT-" + code,
            Label = "Chip " + code, LastSeenUtc = seenAt, Passings = 4, LowStrengthPassings = 1, LowHitsPassings = 2,
            LastStrength = 120, AverageStrength = double.NaN, LastHits = 40, AverageHits = 30.5, OwnerUserId = owner
        };
        var rows = new List<TransponderSeenDTO> { Row("1", PublicOwner), Row("2", PrivateOwner), Row("3", ProfilelessOwner), Row("4", FailingOwner), Row("5", null), Row("6", PublicOwner) };
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, args) =>
        {
            Assert.Equal(nameof(ITimingClient.ListTranspondersSeenAtFacilityAsync), method.Name);
            Assert.Equal((FacilityA, (int?)30), ((Guid)args[0]!, (int?)args[1]));
            return rows;
        });
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, args) =>
        {
            // One batch with every distinct owner; Statistics returns public profiles only (and an id never asked for is ignored).
            Assert.Equal(nameof(IStatisticsClient.ResolvePublicProfileNamesAsync), method.Name);
            var request = (ResolvePublicProfileNamesRequest)args[0]!;
            Assert.Equal(new[] { PublicOwner, PrivateOwner, ProfilelessOwner, FailingOwner }.Order(), request.UserIds.Order());
            return (ICollection<PublicProfileNameDTO>)
            [
                new PublicProfileNameDTO { UserId = PublicOwner, ProfileName = "Kari Rider" },
                new PublicProfileNameDTO { UserId = Guid.NewGuid(), ProfileName = "Hidden Name" },
            ];
        });
        using var host = new WebUiCacheTestHost(timing, statistics);
        host.Authentication.User = FacilityPrincipal((AccessPermissions.TranspondersView, FacilityA));

        var seen = await Service(host, timing, statistics).ListAsync(FacilityA, 30);

        Assert.Equal([("Kari Rider", false), (null, true), (null, true), (null, true), (null, false), ("Kari Rider", false)],
            seen.Select(row => (row.OwnerName, row.OwnerPrivate)));
        Assert.Single(((PlatformServiceTests.TestProxy)(object)statistics).Calls);
        var first = seen[0];
        Assert.Equal(("HT-1", "Chip 1", "MylapsProChip", 4, 1, 2), (first.DisplayCode, first.Label, first.TransponderType, first.Passings, first.LowStrengthPassings, first.LowHitsPassings));
        Assert.Equal(TimeSpan.Zero, first.LastSeenUtc.Offset);
        Assert.Equal(seenAt, first.LastSeenUtc);
        Assert.Equal((120d, (double?)null, 40, 30.5), (first.LastStrength!.Value, first.AverageStrength, first.LastHits!.Value, first.AverageHits!.Value));

        // What the BFF sends: no owner ids and no private profile names.
        var json = JsonSerializer.Serialize(seen, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var owner in new[] { PublicOwner, PrivateOwner, ProfilelessOwner, FailingOwner })
        {
            Assert.DoesNotContain(owner.ToString("D"), json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(owner.ToString("N"), json, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("Hidden Name", json);
        Assert.DoesNotContain("ownerUserId", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TranspondersSeen_BatchesOwnersAndShowsAFailedBatchAsPrivate()
    {
        TransponderSeenDTO Row(Guid owner) => new()
        {
            TransponderId = Guid.NewGuid(), TransponderType = "MylapsProChip", SystemId = "1", DisplayCode = "HT", Label = "",
            LastSeenUtc = DateTimeOffset.UtcNow, Passings = 1, OwnerUserId = owner
        };
        // 250 distinct owners: two batches (200 + 50); the first fails, so only the second batch's names show.
        var owners = Enumerable.Range(1, 250).Select(i => new Guid(i, 0, 0, new byte[8])).ToList();
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((_, _) => owners.Select(Row).ToList());
        var batches = new List<int>();
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, args) =>
        {
            var ids = ((ResolvePublicProfileNamesRequest)args[0]!).UserIds.ToList();
            batches.Add(ids.Count);
            if (batches.Count == 1)
                throw new VeloTime.Module.Statistics.Client.ApiException("failed", 500, "", new Dictionary<string, IEnumerable<string>>(), null);
            return (ICollection<PublicProfileNameDTO>)ids.Select(id => new PublicProfileNameDTO { UserId = id, ProfileName = "Rider" }).ToList();
        });
        using var host = new WebUiCacheTestHost(timing, statistics);
        host.Authentication.User = FacilityPrincipal((AccessPermissions.TranspondersView, FacilityA));

        var seen = await Service(host, timing, statistics).ListAsync(FacilityA, 7);

        Assert.Equal([200, 50], batches);
        Assert.All(seen.Take(200), row => Assert.Equal((null, true), (row.OwnerName, row.OwnerPrivate)));
        Assert.All(seen.Skip(200), row => Assert.Equal(("Rider", false), (row.OwnerName, row.OwnerPrivate)));
    }

    [Fact]
    public async Task TranspondersSeen_NeedsTheEntryGateAndOneOfTheOfferedWindows()
    {
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, _) => throw new NotSupportedException(method.Name));
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, _) => throw new NotSupportedException(method.Name));
        using var host = new WebUiCacheTestHost(timing, statistics);
        var service = Service(host, timing, statistics);

        host.Authentication.User = FacilityPrincipal((AccessPermissions.TimingView, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() => service.ListAsync(FacilityA, 7))).StatusCode);
        host.Authentication.User = FacilityPrincipal((AccessPermissions.TranspondersView, FacilityA));
        Assert.Equal(HttpStatusCode.BadRequest, (await Assert.ThrowsAsync<HttpRequestException>(() => service.ListAsync(FacilityA, 2))).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)timing).Calls);
    }

    [Fact]
    public async Task TranspondersSeen_ForwardsTimingsForbiddenAsTheForbiddenUiError()
    {
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((_, _) =>
            throw new VeloTime.Module.Timing.Client.ApiException("forbidden", 403, "", new Dictionary<string, IEnumerable<string>>(), null));
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, _) => throw new NotSupportedException(method.Name));
        using var host = new WebUiCacheTestHost(timing, statistics);
        // transponders.view at A opens the gate; Timing refuses facility B.
        host.Authentication.User = FacilityPrincipal((AccessPermissions.TranspondersView, FacilityA));
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Service(host, timing, statistics).ListAsync(FacilityB, 7));
        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
    }

    [Fact]
    public async Task TranspondersSeenPage_OffersOnlyPermittedFacilitiesAndShowsPrivateRiders()
    {
        var calls = new List<(Guid Facility, int Days)>();
        var service = PlatformServiceTests.TestProxy.Create<ITranspondersSeenService>((_, args) =>
        {
            calls.Add(((Guid)args[0]!, (int)args[1]!));
            return (IReadOnlyList<TransponderSeenView>)
            [
                new(Guid.NewGuid(), "MylapsProChip", "106187718", "HT-24422", "Club chip", new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero),
                    12, 1, 3, 118, 101.26, 41, 33.5, "Kari Rider", false),
                new(Guid.NewGuid(), "MylapsProChip", "106187719", "", "", new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero),
                    2, 0, 0, null, null, null, null, null, true),
            ];
        });
        var user = TestAccessRendering.FacilityUser((AccessPermissions.TranspondersView, FacilityB), (AccessPermissions.TimingView, FacilityA));

        // A viewer never reaches the derny services (they need facility.manage).
        var html = WebUtility.HtmlDecode(await Render<TranspondersSeenPage>(user, services => services.AddSingleton(service)
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IDernyTransponderService>((method, _) => throw new NotSupportedException(method.Name)))
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IAdminLookupService>((method, _) => throw new NotSupportedException(method.Name)))));

        Assert.Equal([(FacilityB, 7)], calls);
        Assert.Contains("Transponders seen here", html);
        Assert.Contains("Bravo track", html);
        Assert.DoesNotContain("Alpha arena", html);
        Assert.Contains("HT-24422", html);
        Assert.Contains("106187719", html); // no printed code: the system id
        Assert.Contains("Kari Rider", html);
        Assert.Contains("Private rider", html);
        Assert.Contains("118 / 101.3", html);
        Assert.Matches(@"11/30/2026 9:00:00\sAM \+00:00 \[UTC\]", html);
        // Without facility.manage there: no derny section and no row menu.
        Assert.DoesNotContain("Derny transponders", html);
        Assert.DoesNotContain("derny-transponders", html);
        Assert.Equal(AdministrationPolicies.TranspondersSeen, Assert.Single(typeof(TranspondersSeenPage)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()).Policy);
    }

    [Fact]
    public async Task TranspondersSeenPage_OpensOnTheSharedAdminFacilityWithABackLink()
    {
        // docs/facility-admin-overview-plan.md "Shared facility choice": the Overview's facility is every facility page's default.
        var calls = new List<Guid>();
        var service = PlatformServiceTests.TestProxy.Create<ITranspondersSeenService>((_, args) =>
        {
            calls.Add((Guid)args[0]!);
            return (IReadOnlyList<TransponderSeenView>)[];
        });
        var user = TestAccessRendering.FacilityUser((AccessPermissions.TranspondersView, FacilityA), (AccessPermissions.TranspondersView, FacilityB));

        var html = WebUtility.HtmlDecode(await Render<TranspondersSeenPage>(user, services => services.AddSingleton(service)
            .AddTestAdminFacilityChoice(saved: FacilityB)
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IDernyTransponderService>((method, _) => throw new NotSupportedException(method.Name)))
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IAdminLookupService>((method, _) => throw new NotSupportedException(method.Name)))));

        Assert.Equal([FacilityB], calls);
        Assert.Contains($"href=\"admin?facility={FacilityB:D}\"", html);
        Assert.Contains("Overview · Bravo track", html);
    }

    [Fact]
    public async Task TranspondersSeenPage_LetsFacilityAdminsMarkTheDerny()
    {
        var derny = Guid.NewGuid();
        var seen = PlatformServiceTests.TestProxy.Create<ITranspondersSeenService>((_, _) => (IReadOnlyList<TransponderSeenView>)
        [
            new(derny, "MylapsProChip", "106187721", "HT-24425", "Derny", new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero),
                40, 0, 0, null, null, null, null, null, false),
            new(Guid.NewGuid(), "MylapsProChip", "106187718", "HT-24422", "Club chip", new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero),
                12, 1, 3, null, null, null, null, "Kari Rider", false),
        ]);
        var listed = new List<Guid>();
        var dernies = PlatformServiceTests.TestProxy.Create<IDernyTransponderService>((method, args) =>
        {
            listed.Add((Guid)args[0]!);
            return method.Name == nameof(IDernyTransponderService.ListAsync)
                ? (IReadOnlyList<Guid>)[derny] : throw new NotSupportedException(method.Name);
        });
        var lookups = PlatformServiceTests.TestProxy.Create<IAdminLookupService>((method, _) => method.Name switch
        {
            nameof(IAdminLookupService.ResolveTranspondersAsync) => (IReadOnlyList<VeloTime.WebUI.Mud.Client.ViewModel.TransponderOption>)
                [new(derny, "Derny", "HT-24425", "MylapsProChip", null)],
            _ => throw new NotSupportedException(method.Name)
        });
        var admin = TestAccessRendering.FacilityUser((AccessPermissions.TranspondersView, FacilityB), (AccessPermissions.FacilityManage, FacilityB));

        var html = WebUtility.HtmlDecode(await Render<TranspondersSeenPage>(admin, services =>
            services.AddSingleton(seen).AddSingleton(dernies).AddSingleton(lookups)));

        Assert.Equal([FacilityB], listed);
        Assert.Contains("Derny transponders", html);
        Assert.Contains("derny-transponder-chip", html);
        // The derny's row carries the Derny status.
        Assert.Contains(">Derny</span>", html);
    }

    [Fact]
    public async Task LeaderboardExclusionsPage_ListsThePeriodsOfAManagedFacilityInItsOwnTime()
    {
        var listed = new List<Guid>();
        var start = new DateTimeOffset(2026, 12, 5, 17, 0, 0, TimeSpan.Zero);
        var exclusions = PlatformServiceTests.TestProxy.Create<ILeaderboardExclusionService>((method, args) =>
        {
            listed.Add((Guid)args[0]!);
            return method.Name == nameof(ILeaderboardExclusionService.ListAsync)
                ? (IReadOnlyList<VeloTime.Module.Statistics.Interface.Data.LeaderboardExclusionDTO>)
                    [new(Guid.NewGuid(), FacilityB, VeloTime.Module.Statistics.Interface.Data.LeaderboardExclusionKind.Race, "Winter Cup", start, start.AddHours(3), start, start)]
                : throw new NotSupportedException(method.Name);
        });
        var admin = TestAccessRendering.FacilityUser((AccessPermissions.TranspondersView, FacilityA), (AccessPermissions.FacilityManage, FacilityB));

        var html = WebUtility.HtmlDecode(await Render<LeaderboardExclusionsPage>(admin, services => services
            .AddSingleton(exclusions).AddSingleton(TimeProvider.System)
            .AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((_, _) => (IEnumerable<FacilityView>)
                [new FacilityView { Id = FacilityA, Name = "Alpha arena", TimeZone = "UTC" }, new FacilityView { Id = FacilityB, Name = "Bravo track", TimeZone = "Europe/Oslo" }]))));

        Assert.Equal([FacilityB], listed);
        Assert.DoesNotContain("Alpha arena", html);
        Assert.Contains("Winter Cup", html);
        Assert.Matches(@"12/5/2026 6:00\sPM – 9:00\sPM", html); // Europe/Oslo, not the admin's UTC
        Assert.Contains("Times are in the facility's time zone, Europe/Oslo.", html);
        Assert.Equal(AdministrationPolicies.Facilities, Assert.Single(typeof(LeaderboardExclusionsPage)
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()).Policy);
    }

    // Facility pickers and lists

    [Fact]
    public async Task FacilitiesPage_ListsOnlyTheFacilitiesAFacilityAdminManages()
    {
        var facilityAdmin = TestAccessRendering.FacilityUser((AccessPermissions.FacilityManage, FacilityA), (AccessPermissions.DisplaysManage, FacilityB));
        var html = WebUtility.HtmlDecode(await Render<FacilitiesPage>(facilityAdmin, AddInfrastructure));
        Assert.Contains("Alpha arena", html);
        Assert.DoesNotContain("Bravo track", html);
        var platform = WebUtility.HtmlDecode(await Render<FacilitiesPage>(TestAccessRendering.PlatformAdministrator(), AddInfrastructure));
        Assert.Contains("Alpha arena", platform);
        Assert.Contains("Bravo track", platform);
        // Creating a facility needs facility.manage on the platform: only the platform admin gets the "New facility"
        // button (the closed editor drawer carries the same title for both).
        static int Count(string text) => System.Text.RegularExpressions.Regex.Matches(text, "New facility").Count;
        Assert.Equal(Count(html) + 1, Count(platform));
    }

    [Fact]
    public void FacilityAccess_ReadsTheSnapshotClaims()
    {
        var facilities = new[] { new FacilityDTO { Id = FacilityA, Name = "A" }, new FacilityDTO { Id = FacilityB, Name = "B" } };
        var scoped = FacilityAccess.For(TestAccessRendering.FacilityUser((AccessPermissions.EntriesModerate, FacilityA), (AccessPermissions.TimingView, FacilityB)));
        Assert.Equal([FacilityA], scoped.Filter(facilities, f => f.Id, AccessPermissions.EntriesModerate).Select(f => f.Id));
        Assert.Equal([FacilityA, FacilityB], scoped.Filter(facilities, f => f.Id, AccessPermissions.EntriesModerate, AccessPermissions.TimingView).Select(f => f.Id));
        Assert.Empty(scoped.Filter(facilities, f => f.Id, AccessPermissions.DisplaysManage));
        Assert.False(scoped.OnPlatform(AccessPermissions.EntriesModerate));
        Assert.True(scoped.OnFacility(AccessPermissions.EntriesModerate, FacilityA));
        Assert.True(scoped.Satisfies(AdministrationPolicies.EntriesModerate));
        Assert.False(scoped.Satisfies(AdministrationPolicies.Statistics));

        var platform = FacilityAccess.For(TestAccessRendering.PlatformAdministrator());
        Assert.Null(platform.Facilities(AccessPermissions.DisplaysManage));
        Assert.Equal(2, platform.Filter(facilities, f => f.Id, AccessPermissions.DisplaysManage).Count);
        Assert.True(platform.OnPlatform(AccessPermissions.FacilityManage));

        Assert.Empty(FacilityAccess.For(null).Filter(facilities, f => f.Id, AccessPermissions.FacilityManage));
    }

    [Fact]
    public async Task ManagedInstallations_UseTheFacilityFilteredTimingList()
    {
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, args) =>
        {
            Assert.Equal(nameof(ITimingClient.ListManagedInstallationsAsync), method.Name);
            return new List<VeloTime.Module.Timing.Client.InstallationDTO>
            {
                new() { Id = Guid.NewGuid(), AgentId = "agent-a", FacilityId = FacilityA, TimingSystem = new() { Name = "MyLaps_X2" }, TimingPoints = [] }
            };
        });
        var facilities = PlatformServiceTests.TestProxy.Create<VeloTime.Module.Facilities.Client.IFacilitiesClient>((method, _) => throw new NotSupportedException(method.Name));
        using var host = new WebUiCacheTestHost(timing, facilities);
        host.Authentication.User = FacilityPrincipal((AccessPermissions.TimingView, FacilityA));
        var service = new InfrastructureAdministrationService(facilities, timing, host.Cache);

        Assert.Equal(["agent-a"], (await service.GetManagedInstallationsAsync(FacilityA)).Select(i => i.AgentId));
        Assert.Single(await service.GetManagedInstallationsAsync(Guid.Empty));
        // The facility filter is forwarded; an empty id means every permitted facility.
        Assert.Equal([FacilityA, null], ((PlatformServiceTests.TestProxy)(object)timing).Calls.Select(call => (Guid?)call.Arguments[0]));
        // A display admin holds no timing permission: the BFF refuses before Timing is called.
        host.Authentication.User = FacilityPrincipal((AccessPermissions.DisplaysManage, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() => service.GetManagedInstallationsAsync())).StatusCode);
        // Installation edits need the Timing.Installations.Admin gate (timing.manage anywhere), not Timing.Admin.
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.DeleteInstallationAsync(Guid.NewGuid()))).StatusCode);
    }

    [Fact]
    public async Task InstallationFacilityChange_SendsItsDateAsUtcAndReadsTheHistory()
    {
        var (id, moved) = (Guid.NewGuid(), new DateTime(2026, 6, 1, 8, 30, 0, DateTimeKind.Utc));
        var foreign = false;
        var saved = new List<VeloTime.Module.Timing.Client.SaveInstallationRequest>();
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, args) =>
        {
            if (method.Name == nameof(ITimingClient.GetInstallationFacilityAssignmentsAsync))
                return new List<VeloTime.Module.Timing.Client.InstallationFacilityAssignmentDTO>
                {
                    new() { Id = Guid.NewGuid(), InstallationId = foreign ? Guid.NewGuid() : id, FacilityId = FacilityB, ValidToUtc = moved },
                    new() { Id = Guid.NewGuid(), InstallationId = id, FacilityId = FacilityA, ValidFromUtc = moved }
                };
            Assert.Equal(nameof(ITimingClient.UpdateManagedInstallationAsync), method.Name);
            var body = (VeloTime.Module.Timing.Client.SaveInstallationRequest)args[1]!;
            saved.Add(body);
            return new VeloTime.Module.Timing.Client.InstallationDTO
                { Id = id, AgentId = body.AgentId, FacilityId = body.FacilityId ?? Guid.Empty, TimingSystem = new() { Name = "MyLaps_X2" }, TimingPoints = [] };
        });
        var facilities = PlatformServiceTests.TestProxy.Create<VeloTime.Module.Facilities.Client.IFacilitiesClient>((method, _) => throw new NotSupportedException(method.Name));
        using var host = new WebUiCacheTestHost(timing, facilities);
        host.Authentication.User = FacilityPrincipal((AccessPermissions.TimingManage, FacilityA));
        var service = new InfrastructureAdministrationService(facilities, timing, host.Cache);
        var request = new VeloTime.Module.Timing.Interface.Data.SaveInstallationRequest(FacilityA, "agent", "MyLaps_X2", "");

        await service.SaveInstallationAsync(id, request);
        await service.SaveInstallationAsync(id, request with { FacilityValidFromUtc = moved });
        await service.SaveInstallationAsync(id, request with { FacilityAppliesToAllHistory = true, FacilityReplacedAssignmentIds = [id] });
        // Leaving an installation unassigned is a valid save.
        Assert.Equal(Guid.Empty, (await service.SaveInstallationAsync(id, request with { FacilityId = null })).FacilityId);

        Assert.Equal([(null, null), (new DateTimeOffset(moved), null), (null, true), (null, null)],
            saved.Select(body => (body.FacilityValidFromUtc, body.FacilityAppliesToAllHistory)));
        Assert.Equal([null, null, 1, null], saved.Select(body => body.FacilityReplacedAssignmentIds?.Count));
        var history = await service.GetInstallationFacilityAssignmentsAsync(id);
        Assert.Equal([(FacilityB, null, moved), (FacilityA, moved, null)],
            history.Select(assignment => (assignment.FacilityId, assignment.ValidFromUtc, assignment.ValidToUtc)));
        Assert.Equal(DateTimeKind.Utc, history[1].ValidFromUtc!.Value.Kind);

        foreign = true;
        await Assert.ThrowsAnyAsync<Exception>(() => service.GetInstallationFacilityAssignmentsAsync(id));
        host.Authentication.User = FacilityPrincipal((AccessPermissions.TimingView, FacilityA));
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.GetInstallationFacilityAssignmentsAsync(id))).StatusCode);
    }

    [Fact]
    public async Task FacilitySports_MapTheSportAndSessionGapBothWays()
    {
        var from = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var facilities = PlatformServiceTests.TestProxy.Create<VeloTime.Module.Facilities.Client.IFacilitiesClient>((method, args) =>
        {
            var assignments = new List<VeloTime.Module.Facilities.Client.FacilitySportAssignmentDTO>
            {
                new() { Sport = VeloTime.Module.Facilities.Client.SportType.TrackCycling, ValidFromUtc = null, ValidToUtc = from },
                new() { Sport = VeloTime.Module.Facilities.Client.SportType.LongTrackSkating, ValidFromUtc = from, ValidToUtc = null, SessionGap = "00:30:00" }
            };
            if (method.Name == nameof(VeloTime.Module.Facilities.Client.IFacilitiesClient.GetFacilitySportsAsync)) return assignments;
            Assert.Equal(nameof(VeloTime.Module.Facilities.Client.IFacilitiesClient.SetFacilitySportAsync), method.Name);
            var body = Assert.IsType<VeloTime.Module.Facilities.Client.SetFacilitySportRequest>(args[1]);
            Assert.Equal((VeloTime.Module.Facilities.Client.SportType.LongTrackSkating, from, "00:30:00"), (body.Sport, body.ValidFromUtc!.Value, body.SessionGap));
            Assert.Null(body.PrimaryMetric);
            return new VeloTime.Module.Facilities.Client.SetFacilitySportResponse { ChangeId = Guid.NewGuid(), Assignments = assignments };
        });
        var timing = PlatformServiceTests.TestProxy.Create<ITimingClient>((method, _) => throw new NotSupportedException(method.Name));
        using var host = new WebUiCacheTestHost(timing, facilities);
        host.Authentication.User = FacilityPrincipal((AccessPermissions.FacilityManage, FacilityA));
        var service = new InfrastructureAdministrationService(facilities, timing, host.Cache);

        var read = await service.GetFacilitySportsAsync(FacilityA);
        Assert.Equal(TimeSpan.FromMinutes(30), read[1].SessionGap);
        Assert.Equal(VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating, read[1].Sport);
        var saved = await service.SetFacilitySportAsync(FacilityA, new()
        {
            Sport = VeloTime.Module.Facilities.Interface.Sports.SportType.LongTrackSkating, ValidFromUtc = from, ValidToUtc = null,
            SessionGap = TimeSpan.FromMinutes(30)
        });
        Assert.NotNull(saved.ChangeId);
        Assert.Equal(2, saved.Assignments.Count);
    }

    [Fact]
    public async Task EntryModeration_PassesRiderHiddenToTheUi()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((method, _) =>
        {
            Assert.Equal(nameof(IStatisticsClient.ListAdminStatisticsEntriesAsync), method.Name);
            return new AdminStatisticsEntriesPageDTO
            {
                Items =
                [
                    new AdminStatisticsEntryDTO
                    {
                        Id = Guid.NewGuid(), StatisticsItemId = Guid.NewGuid(), StatisticsItemName = "Flying 200", StatisticsItemConfigId = Guid.NewGuid(),
                        StatisticsItemConfigType = 0, FacilityId = FacilityA, TransponderId = Guid.NewGuid(), Duration = "00:00:11.5000000",
                        IsValid = true, RiderHidden = true
                    }
                ]
            };
        });
        using var host = new WebUiCacheTestHost(statistics);
        host.Authentication.User = FacilityPrincipal((AccessPermissions.EntriesModerate, FacilityA));
        var page = await host.StatisticsAdministration(statistics).ListEntriesAsync(new());
        var entry = Assert.Single(page.Items);
        Assert.True(entry.RiderHidden);
        Assert.Null(entry.ProfileName);
        Assert.Null(entry.StatsProfileUserId);

        // Statistics.Admin (definitions) alone no longer opens entry moderation.
        host.Authentication.User = PlatformPrincipal(AccessPermissions.StatisticsDefinitionsManage);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAsync<HttpRequestException>(() =>
            host.StatisticsAdministration(statistics).ListEntriesAsync(new()))).StatusCode);
    }

    private static TranspondersSeenService Service(WebUiCacheTestHost host, ITimingClient timing, IStatisticsClient statistics) =>
        new(timing, statistics, host.Cache, NullLogger<TranspondersSeenService>.Instance);

    /// <summary>A signed-in server principal with facility grants only, as <c>AccessClaimsTransformation</c> leaves it.</summary>
    private static ClaimsPrincipal FacilityPrincipal(params (string Permission, Guid Facility)[] grants) => WithSnapshot(new AccessSnapshotDTO
    {
        Permissions = grants.Select(grant => new AccessPermissionEntry(grant.Permission, AccessObjectTypes.Facility, grant.Facility)).ToList()
    });

    private static ClaimsPrincipal PlatformPrincipal(string permission) => WithSnapshot(new AccessSnapshotDTO
    {
        Permissions = [new AccessPermissionEntry(permission, AccessObjectTypes.Platform, null)]
    });

    private static ClaimsPrincipal WithSnapshot(AccessSnapshotDTO snapshot) => new(new ClaimsIdentity(
        [.. WebUiCacheTestHost.Principal(admin: false).Claims, .. AccessClaims.ToClaims(snapshot)], "test"));

    private static void AddInfrastructure(IServiceCollection services) =>
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IInfrastructureAdministrationService>((method, _) => method.Name switch
        {
            nameof(IInfrastructureAdministrationService.GetFacilitiesAsync) => (IReadOnlyList<FacilityDTO>)
                [new FacilityDTO { Id = FacilityA, Name = "Alpha arena" }, new FacilityDTO { Id = FacilityB, Name = "Bravo track" }],
            _ => throw new NotSupportedException(method.Name)
        }));

    private static async Task<string> Render<TPage>(ClaimsPrincipal user, Action<IServiceCollection> configure) where TPage : IComponent
    {
        var services = new ServiceCollection();
        services.AddTestAuthenticationState(user);
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTestAdminFacilityChoice();
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton<UnsavedChangesTracker>();
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            nameof(IFacilityService.GetFacilitiesAsync) or nameof(IFacilityService.GetVisibleFacilitiesAsync) => (IEnumerable<FacilityView>)
                [new FacilityView { Id = FacilityA, Name = "Alpha arena" }, new FacilityView { Id = FacilityB, Name = "Bravo track" }],
            _ => throw new NotSupportedException(method.Name)
        }));
        configure(services);
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var previous = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            return await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(DisplayTestRendering.Parameters<TPage>())).ToHtmlString());
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = previous; }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/admin");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}
