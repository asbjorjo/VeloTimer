using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Common;
using VeloTime.Module.Statistics.Interface.Data;
using TimingContracts = VeloTime.Module.Timing.Interface.Data;
using FacilitiesContracts = VeloTime.Module.Facilities.Interface.Data;
using VeloTime.WebUI.Mud;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using VeloTime.WebUI.Mud.Endpoints;
using ZiggyCreatures.Caching.Fusion;

namespace VeloTime.Platform.Test;

public sealed partial class WebUiBffTests
{
    private static readonly Guid ResourceId = Guid.Parse("fa886b15-035b-43fe-984a-04c8ce566122");

    [Theory]
    [InlineData("velotime-admin", true, true, true)]
    [InlineData("facilities-admin", true, false, true)]
    [InlineData("timing-admin", false, true, true)]
    [InlineData("statistics-admin", false, false, false)]
    [InlineData("user", false, false, false)]
    public async Task InfrastructureAdministration_EnforcesWriteAndScopedLinkRoles(string role, bool facilities, bool timing, bool linking)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role={role}");
        Assert.Equal(facilities ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync("api/admin/facilities", new FacilitiesContracts.SaveFacilityRequest("Track", "Europe/Oslo"))).StatusCode);
        Assert.Equal(timing ? HttpStatusCode.OK : HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync("api/admin/timing/installations", new TimingContracts.SaveInstallationRequest(ResourceId, "agent", "Unknown", ""))).StatusCode);
        Assert.Equal(linking ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden,
            (await client.PutAsJsonAsync($"api/admin/coursepoints/{ResourceId}/timing-link", new FacilitiesContracts.SetCoursePointTimingLinkRequest(null))).StatusCode);
    }

    [Fact]
    public async Task InfrastructureHttpService_ForwardsEveryManagementOperation()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=velotime-admin");
        var service = new InfrastructureAdministrationHttpService(client);
        Assert.Empty(await service.GetFacilitiesAsync());
        Assert.Empty(await service.GetLayoutsAsync(ResourceId));
        Assert.Empty(await service.GetInstallationsAsync());
        Assert.Equal(ResourceId, (await service.SaveFacilityAsync(null, new("Track", "Europe/Oslo"))).Id);
        Assert.Equal("Renamed", (await service.SaveFacilityAsync(ResourceId, new("Renamed", "Europe/Oslo"))).Name);
        var startId = Guid.NewGuid(); var endId = Guid.NewGuid();
        var layout = new FacilitiesContracts.SaveCourseLayoutRequest([new(startId, "Start"), new(endId, "End")], [new(Guid.NewGuid(), startId, endId, 250)]);
        Assert.Equal(ResourceId, (await service.CreateLayoutAsync(ResourceId, layout)).Id);
        Assert.Equal(ResourceId, (await service.GetLayoutHistoryAsync(ResourceId, ResourceId)).LayoutId);
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(ResourceId, (await service.SetLayoutRevisionAsync(ResourceId, ResourceId, new()
        {
            Points = layout.Points, Segments = layout.Segments, ValidFromUtc = from, ValidToUtc = null
        })).RevisionId);
        Assert.Single((await service.SetLayoutAssignmentAsync(ResourceId, ResourceId, new()
        {
            InUse = true, ValidFromUtc = from, ValidToUtc = null
        })).Assignments);
        await service.SetTimingLinkAsync(startId, null);
        await service.DeleteLayoutAsync(ResourceId, ResourceId);
        await service.DeleteFacilityAsync(ResourceId);
        var installation = new TimingContracts.SaveInstallationRequest(ResourceId, "agent", "MyLaps_X2", "Finish");
        Assert.Equal("agent", (await service.SaveInstallationAsync(null, installation)).AgentId);
        Assert.Equal("Finish", (await service.SaveInstallationAsync(ResourceId, installation)).Description);
        Assert.Equal("loop", (await service.SaveTimingPointAsync(ResourceId, null, new("loop", "Finish"))).SystemId);
        Assert.Equal(ResourceId, (await service.SaveTimingPointAsync(ResourceId, ResourceId, new("loop", "Finish"))).Id);
        await service.DeleteTimingPointAsync(ResourceId, ResourceId);
        await service.DeleteInstallationAsync(ResourceId);
        var proxy = (PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<IInfrastructureAdministrationService>();
        Assert.Equal(18, proxy.Calls.Count);
    }

    [Fact]
    public async Task InfrastructureMutations_RejectMissingAntiforgery()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app, antiforgery: false);
        await client.GetAsync("signin?role=velotime-admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("api/admin/facilities", new FacilitiesContracts.SaveFacilityRequest("Track", "Europe/Oslo"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"api/admin/coursepoints/{ResourceId}/timing-link", new FacilitiesContracts.SetCoursePointTimingLinkRequest(null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"api/admin/timing/installations/{ResourceId}/points", new TimingContracts.SaveTimingPointRequest("loop", "Finish"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"api/admin/facilities/{ResourceId}")).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<IInfrastructureAdministrationService>()).Calls);
    }

    [Fact]
    public async Task InfrastructureDependencyFailures_PreserveSafeServiceUnavailableMessage()
    {
        var service = PlatformServiceTests.TestProxy.Create<IInfrastructureAdministrationService>((_, _) =>
            throw new HttpRequestException("Dependencies could not be verified. No changes were saved.", null, HttpStatusCode.ServiceUnavailable));
        await using var app = await CreateAppAsync(infrastructure: service);
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=velotime-admin");
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => new InfrastructureAdministrationHttpService(client).DeleteFacilityAsync(ResourceId));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode);
        Assert.Contains("No changes were saved", exception.Message);
    }

    [Theory]
    [InlineData("timing-admin", HttpStatusCode.OK)]
    [InlineData("velotime-admin", HttpStatusCode.OK)]
    [InlineData("statistics-admin", HttpStatusCode.Forbidden)]
    [InlineData("facilities-admin", HttpStatusCode.Forbidden)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task TransponderAdministration_EnforcesTimingRole(string role, HttpStatusCode status)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role={role}");
        Assert.Equal(status, (await client.GetAsync("api/admin/timing/transponders")).StatusCode);
    }

    [Fact]
    public async Task DeadLetters_CarryEveryCallAndItsFailureReason()
    {
        var backend = new FakeDeadLetterService();
        await using var app = await CreateAppAsync(configure: services => services.AddSingleton<IDeadLetterService>(backend));
        using var client = CreateClient(app, antiforgery: true);
        await client.GetAsync("signin?role=velotime-admin");
        var service = new DeadLetterHttpService(client);

        Assert.Equal(3, (await service.GetQueuesAsync()).Count);
        var page = await service.GetPageAsync("velotime-agent", "timing", 2, 3);
        Assert.Equal([2, 3, 4], page.Messages.Select(message => message.SequenceNumber));
        Assert.Equal(5, page.NextSequenceNumber);
        Assert.Equal("message-2", (await service.GetAsync("velotime-agent", "timing", 2)).Message.MessageId);
        Assert.Equal(1, (await service.ResubmitAsync("velotime-agent", "timing", [2])).Completed);
        Assert.Equal([99], (await service.DeleteAsync("velotime-agent", "timing", [3, 99])).Remaining);
        Assert.Equal([true, false], backend.Actions.Select(action => action.Resubmit));
        Assert.Equal(HttpStatusCode.NotFound, (await Assert.ThrowsAsync<HttpRequestException>(() => service.GetAsync("velotime-agent", "timing", 2))).StatusCode);

        backend.Failure = new HttpRequestException("Service Bus could not be reached.", null, HttpStatusCode.ServiceUnavailable);
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => service.GetQueuesAsync());
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "Service Bus could not be reached."), (failure.StatusCode, failure.Message));
    }

    /// <summary>
    /// The browser reads "+00:00" into a DateTime as its own local time, so the times must stay DateTimeOffset all the way.
    /// </summary>
    [Fact]
    public async Task DeadLetters_KeepTheInstantOnTheWayToTheBrowser()
    {
        var sent = new DateTimeOffset(2026, 12, 8, 12, 0, 1, TimeSpan.Zero);
        var timing = PlatformServiceTests.TestProxy.Create<VeloTime.Module.Timing.Client.ITimingClient>((method, _) => method.Name switch
        {
            "GetDeadLetterQueuesAsync" => new List<VeloTime.Module.Timing.Client.DeadLetterQueueDTO>
                { new() { Topic = "velotime-agent", Subscription = "timing", Count = 1, OldestEnqueuedAtUtc = sent } },
            "GetDeadLettersAsync" => new VeloTime.Module.Timing.Client.DeadLetterPage { Messages = [new() { SequenceNumber = 1, EnqueuedAtUtc = sent }] },
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(configure: services => services.AddSingleton<IDeadLetterService>(
            new VeloTime.WebUI.Mud.Services.DeadLetterService(new VeloTime.WebUI.Mud.Services.DeadLetterTimingClient(timing))));
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=velotime-admin");
        var service = new DeadLetterHttpService(client);

        object? oldest = Assert.Single(await service.GetQueuesAsync()).OldestEnqueuedAtUtc;
        object enqueued = Assert.Single((await service.GetPageAsync("velotime-agent", "timing", 0, 1)).Messages).EnqueuedAtUtc;

        Assert.Equal(sent, Assert.IsType<DateTimeOffset>(oldest));
        Assert.Equal(sent, Assert.IsType<DateTimeOffset>(enqueued));
    }

    [Theory]
    [InlineData("velotime-admin", false, HttpStatusCode.BadRequest)]
    [InlineData("timing-admin", true, HttpStatusCode.Forbidden)]
    [InlineData("user", true, HttpStatusCode.Forbidden)]
    public async Task DeadLetters_NeedAPlatformAdministratorAndAntiforgery(string role, bool antiforgery, HttpStatusCode status)
    {
        var backend = new FakeDeadLetterService();
        await using var app = await CreateAppAsync(configure: services => services.AddSingleton<IDeadLetterService>(backend));
        using var client = CreateClient(app, antiforgery);
        await client.GetAsync($"signin?role={role}");

        foreach (var action in new[] { "resubmit", "delete" })
            Assert.Equal(status, (await client.PostAsJsonAsync($"api/admin/dead-letters/velotime-agent/timing/{action}",
                new TimingContracts.DeadLetterActionRequest([1]))).StatusCode);
        Assert.Equal(role == "velotime-admin" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await client.GetAsync("api/admin/dead-letters")).StatusCode);
        Assert.Empty(backend.Actions);
    }

    [Theory]
    [InlineData("timing-admin", HttpStatusCode.OK)]
    [InlineData("velotime-admin", HttpStatusCode.OK)]
    [InlineData("statistics-admin", HttpStatusCode.Forbidden)]
    [InlineData("facilities-admin", HttpStatusCode.Forbidden)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task LoopHealth_EnforcesTimingRoleAndIsNotCached(string role, HttpStatusCode status)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role={role}");
        using var response = await client.GetAsync("api/admin/timing/loop-health");
        Assert.Equal(status, response.StatusCode);
        if (status == HttpStatusCode.OK)
        {
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            var overview = await new LoopHealthAdministrationHttpService(client).GetOverviewAsync();
            Assert.Empty(overview.Installations);
        }
    }

    [Fact]
    public async Task TransponderHttpService_RoutesSelfAndAdminMutationsSeparately()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=user");
        var service = new TransponderManagementHttpService(client);
        Assert.Empty((await service.GetTranspondersAsync(false)).Items);
        await service.RegisterAsync("FF-87718", false);
        await service.EndOwnershipAsync(ResourceId, false);
        await service.DeleteOwnershipAsync(ResourceId, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("api/admin/timing/ownerships",
            new TimingContracts.SaveTransponderOwnershipRequest(ResourceId, ResourceId, DateTimeOffset.UtcNow, null))).StatusCode);
        var proxy = (PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<ITransponderManagementService>();
        Assert.Equal(4, proxy.Calls.Count);
        Assert.All(proxy.Calls, call => Assert.Equal(false, call.Arguments[call.Method.Name == nameof(ITransponderManagementService.GetTranspondersAsync) ? 0 : 1]));

        await client.GetAsync("signin?role=timing-admin");
        await service.GetTranspondersAsync(true);
        await service.RegisterAsync("FF-87718", true);
        await service.SaveOwnershipAsync(null, new(ResourceId, ResourceId, DateTimeOffset.UtcNow, null));
        await service.SaveOwnershipAsync(ResourceId, new(ResourceId, ResourceId, DateTimeOffset.UtcNow.AddDays(-1), null));
        await service.EndOwnershipAsync(ResourceId, true);
        await service.DeleteOwnershipAsync(ResourceId, true);
        Assert.Equal(10, proxy.Calls.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TransponderRegistration_ForwardsDatesOwnerAndConfirmation(bool administration, bool confirmation)
    {
        var start = new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero);
        var request = new TimingContracts.RegisterTransponderRequest("FF-87718", start, start.AddHours(23),
            administration ? ResourceId : null, confirmation ? "confirmed-snapshot" : null);
        var expected = new TimingContracts.RegisterTransponderResult(confirmation, confirmation ? "current-snapshot" : null,
            confirmation ? [new(ResourceId, ResourceId, ResourceId, start.AddDays(-1), null)] : []);
        var backend = PlatformServiceTests.TestProxy.Create<ITransponderManagementService>((method, arguments) =>
        {
            Assert.Equal(nameof(ITransponderManagementService.RegisterOwnershipAsync), method.Name);
            Assert.Equal(request, Assert.IsType<TimingContracts.RegisterTransponderRequest>(arguments[0]));
            Assert.Equal(administration, arguments[1]);
            return expected;
        });
        await using var app = await CreateAppAsync(transponders: backend);
        using var client = CreateClient(app);
        await client.GetAsync(administration ? "signin?role=timing-admin" : "signin?role=user");

        var result = await new TransponderManagementHttpService(client).RegisterOwnershipAsync(request, administration);

        Assert.Equal(expected.RequiresConfirmation, result.RequiresConfirmation);
        Assert.Equal(expected.ConfirmationToken, result.ConfirmationToken);
        Assert.Equal(expected.ExistingOwnerships, result.ExistingOwnerships);
        Assert.Single(((PlatformServiceTests.TestProxy)(object)backend).Calls);
    }

    [Theory]
    [InlineData("api/transponders/register", "user", false, HttpStatusCode.BadRequest)]
    [InlineData("api/admin/timing/transponders/register", "timing-admin", false, HttpStatusCode.BadRequest)]
    [InlineData("api/admin/timing/transponders/register", "user", true, HttpStatusCode.Forbidden)]
    public async Task TransponderRegistration_ProtectsAntiforgeryAndAdminRoute(string path, string role, bool antiforgery, HttpStatusCode status)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app, antiforgery);
        await client.GetAsync($"signin?role={role}");

        var response = await client.PostAsJsonAsync(path, new TimingContracts.RegisterTransponderRequest("FF-87718", DateTimeOffset.UtcNow, null));

        Assert.Equal(status, response.StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<ITransponderManagementService>()).Calls);
    }

    [Fact]
    public async Task TransponderRegistration_PreservesConflictDetails()
    {
        var backend = PlatformServiceTests.TestProxy.Create<ITransponderManagementService>((_, _) =>
            throw new HttpRequestException("The ownership period conflicts with an existing ownership.", null, HttpStatusCode.Conflict));
        await using var app = await CreateAppAsync(transponders: backend);
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=user");

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new TransponderManagementHttpService(client).RegisterOwnershipAsync(new("FF-87718", DateTimeOffset.UtcNow, null), false));

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("conflicts with an existing ownership", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransponderRegistration_ServerAdapterMapsGeneratedClientContracts(bool administration)
    {
        var start = new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero);
        var request = new TimingContracts.RegisterTransponderRequest("FF-87718", start, start.AddHours(23),
            administration ? ResourceId : null, "previous-snapshot");
        var timing = PlatformServiceTests.TestProxy.Create<VeloTime.Module.Timing.Client.ITimingClient>((method, arguments) =>
        {
            Assert.Equal(administration ? "RegisterTransponderOwnershipAsync" : "RegisterMyTransponderAsync", method.Name);
            var body = Assert.IsType<VeloTime.Module.Timing.Client.RegisterTransponderRequest>(arguments[0]);
            Assert.Equal(request.Code, body.Code);
            Assert.Equal(request.OwnedFrom, body.OwnedFrom);
            Assert.Equal(request.OwnedTo, body.OwnedTo);
            Assert.Equal(request.OwnerId, body.OwnerId);
            Assert.Equal(request.ConfirmationToken, body.ConfirmationToken);
            return new VeloTime.Module.Timing.Client.RegisterTransponderResult
            {
                RequiresConfirmation = true, ConfirmationToken = "current-snapshot",
                ExistingOwnerships = [new()
                {
                    Id = ResourceId, TransponderId = ResourceId, OwnerId = ResourceId,
                    OwnedFrom = start.AddDays(-1), OwnedTo = null
                }]
            };
        });

        var result = await new VeloTime.WebUI.Mud.Services.TransponderManagementService(timing, NoContentClientCallTests.UnusedOwners())
            .RegisterOwnershipAsync(request, administration);

        Assert.True(result.RequiresConfirmation);
        Assert.Equal("current-snapshot", result.ConfirmationToken);
        var ownership = Assert.Single(result.ExistingOwnerships);
        Assert.Equal(ResourceId, ownership.Id);
        Assert.Equal(start.AddDays(-1), ownership.OwnedFrom);
        Assert.Null(ownership.OwnedTo);
    }

    [Theory]
    [InlineData("statistics-admin", HttpStatusCode.OK)]
    [InlineData("velotime-admin", HttpStatusCode.OK)]
    [InlineData("timing-admin", HttpStatusCode.Forbidden)]
    [InlineData("facilities-admin", HttpStatusCode.Forbidden)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task StatisticsAdministration_EnforcesRoleInBff(string role, HttpStatusCode status)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync($"signin?role={role}");
        Assert.Equal(status, (await client.GetAsync("api/admin/statistics/items")).StatusCode);
        Assert.Equal(status, (await client.GetAsync("api/admin/statistics/configurations")).StatusCode);
    }

    [Fact]
    public async Task StatisticsAdministration_RejectsMissingAntiforgeryAndPreservesConflicts()
    {
        var service = PlatformServiceTests.TestProxy.Create<IStatisticsAdministrationService>((_, _) =>
            throw new HttpRequestException("This item is referenced by 2 configurations.", null, HttpStatusCode.Conflict));
        await using var app = await CreateAppAsync(administration: service);
        using var unprotected = CreateClient(app, antiforgery: false);
        await unprotected.GetAsync("signin?role=statistics-admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await unprotected.DeleteAsync($"api/admin/statistics/items/{ResourceId}")).StatusCode);

        using var client = CreateClient(app);
        await client.GetAsync("signin?role=statistics-admin");
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => new StatisticsAdministrationHttpService(client).DeleteItemAsync(ResourceId));
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
        Assert.Contains("2 configurations", exception.Message);
    }

    [Fact]
    public async Task StatisticsAdministrationHttpService_ForwardsMutationsAndContracts()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=statistics-admin");
        var service = new StatisticsAdministrationHttpService(client);
        Assert.Empty(await service.GetItemsAsync());
        Assert.Empty(await service.GetConfigurationsAsync());
        await service.SaveItemAsync(null, new("Lap", "", 250));
        await service.SaveItemAsync(ResourceId, new("Lap", "Updated", 250));
        var configuration = new SaveStatisticsConfigurationRequest(ResourceId, StatisticsConfigurationType.Simple, ResourceId, ResourceId, null, null);
        await service.SaveConfigurationAsync(null, configuration);
        await service.SaveConfigurationAsync(ResourceId, configuration);
        await service.DeleteConfigurationAsync(ResourceId);
        await service.DeleteItemAsync(ResourceId);
        var proxy = (PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<IStatisticsAdministrationService>();
        Assert.Equal(8, proxy.Calls.Count);
    }

    [Theory]
    [InlineData("facilities")]
    [InlineData("facilities/fa886b15-035b-43fe-984a-04c8ce566122/layouts")]
    [InlineData("layouts/fa886b15-035b-43fe-984a-04c8ce566122")]
    public async Task PublicReads_DoNotRequireLogin(string path)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        using var response = await client.GetAsync("api/" + path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("timing/installations")]
    [InlineData("timing/installations/fa886b15-035b-43fe-984a-04c8ce566122")]
    [InlineData("facilities/fa886b15-035b-43fe-984a-04c8ce566122/installations")]
    [InlineData("profile/username")]
    [InlineData("profile/accounts")]
    [InlineData("admin/statistics/items")]
    [InlineData("admin/statistics/configurations")]
    [InlineData("transponders")]
    [InlineData("admin/timing/transponders")]
    [InlineData("transponder-status/fa886b15-035b-43fe-984a-04c8ce566122")]
    [InlineData("admin/lookups/facilities")]
    [InlineData("admin/lookups/installations")]
    [InlineData("admin/timing/loop-health")]
    [InlineData("admin/timing/installations/fa886b15-035b-43fe-984a-04c8ce566122/loop-health?fromUtc=2026-11-28T00:00:00Z&toUtc=2026-11-28T01:00:00Z")]
    public async Task ProtectedReads_Return401WithoutRedirect(string path)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        using var response = await client.GetAsync("api/" + path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("PUT", "timing/installations/fa886b15-035b-43fe-984a-04c8ce566122")]
    [InlineData("POST", "profile/accounts/google/link")]
    [InlineData("DELETE", "profile/accounts/google")]
    [InlineData("DELETE", "ownerships/fa886b15-035b-43fe-984a-04c8ce566122")]
    [InlineData("POST", "ownerships/fa886b15-035b-43fe-984a-04c8ce566122/end")]
    public async Task Mutations_RejectMissingAntiforgeryToken(string method, string path)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app, antiforgery: false);
        await client.GetAsync("signin?role=timing-admin");
        using var request = new HttpRequestMessage(new HttpMethod(method), "api/" + path);
        request.Content = method == "PUT" ? JsonContent.Create(new InstallationView { Id = ResourceId })
            : method == "POST" ? JsonContent.Create("/profile") : null;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task HttpServices_ReadAndMutateThroughCookieAuthenticatedBff()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=timing-admin");
        var timing = new TimingHttpService(client);
        var profile = new ProfileHttpService(client);
        var facilities = new FacilityHttpService(client);

        Assert.Equal(ResourceId, Assert.Single(await timing.GetInstallationsAsync(CancellationToken.None)).Id);
        Assert.Equal(ResourceId, (await timing.GetInstallationAsync(ResourceId, CancellationToken.None)).Id);
        Assert.Single(await facilities.GetInstallationsAsync(ResourceId, CancellationToken.None));
        await timing.UpdateInstallationAsync(new InstallationView { Id = ResourceId, Description = "Edited" });
        Assert.Equal("rider", await profile.GetUsernameAsync());
        Assert.Empty(await profile.GetLinkedAccountsAsync());
        Assert.Equal("https://identity.example/link", await profile.GetLinkAccountAsync("/profile", "google"));
        await profile.DeleteLinkedAccountAsync("google");

        var calls = ((PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<ITimingService>()).Calls;
        Assert.Contains(calls, call => call.Method.Name == nameof(ITimingService.UpdateInstallationAsync)
            && ((InstallationView)call.Arguments[0]!).Description == "Edited");
        var profileCalls = ((PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<IProfileService>()).Calls;
        Assert.Contains(profileCalls, call => call.Method.Name == nameof(IProfileService.GetLinkAccountAsync)
            && Equals(call.Arguments[0], "http://localhost/profile"));
        Assert.Contains(profileCalls, call => call.Method.Name == nameof(IProfileService.DeleteLinkedAccountAsync));
        using var response = await client.GetAsync("api/profile/username");
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Update_RejectsMismatchedRouteId()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=timing-admin");
        using var response = await client.PutAsJsonAsync($"api/timing/installations/{ResourceId}", new InstallationView { Id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var service = (PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<ITimingService>();
        Assert.Empty(service.Calls);
    }

    [Theory]
    [InlineData("https://outside.example/profile")]
    [InlineData("//outside.example/profile")]
    [InlineData("\\outside.example/profile")]
    [InlineData("javascript:alert(1)")]
    public async Task ProfileLink_RejectsExternalRedirects(string redirect)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        using var response = await client.PostAsJsonAsync("api/profile/accounts/google/link", redirect);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task BestResultsHttpService_ForwardsFiltersAnonymouslyAndReturnsNamedRows()
    {
        var facilityId = Guid.NewGuid();
        var from = new DateTimeOffset(2026, 9, 29, 14, 0, 0, TimeSpan.FromHours(2));
        var to = from.AddDays(30);
        var expected = new BestStatisticsResultView(Guid.NewGuid(), "Lap", "Public rider", "Arena", TimeSpan.FromSeconds(20), 45);
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((method, args) =>
        {
            Assert.Equal(nameof(IStatisticsService.GetBestResultsAsync), method.Name);
            Assert.Equal(facilityId, args[0]);
            Assert.Equal(from.ToUniversalTime(), args[1]);
            Assert.Equal(to.ToUniversalTime(), args[2]);
            return (IReadOnlyList<BestStatisticsResultView>)new[] { expected };
        });
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app);
        Assert.Equal(expected, Assert.Single(await new StatisticsHttpService(client).GetBestResultsAsync(facilityId, from, to)));
        using var response = await client.GetAsync($"api/statistics/best-results?facilityId={facilityId}&from=2026-09-29T12:00:00Z&to=2026-10-29T12:00:00Z");
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task BestResultsHttpService_OmitsUnsetFilters()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, args) =>
        {
            Assert.Null(args[0]);
            Assert.Null(args[1]);
            Assert.Null(args[2]);
            return (IReadOnlyList<BestStatisticsResultView>)Array.Empty<BestStatisticsResultView>();
        });
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app);
        Assert.Empty(await new StatisticsHttpService(client).GetBestResultsAsync());
    }

    [Theory]
    [InlineData("facilityId=00000000-0000-0000-0000-000000000000")]
    [InlineData("facilityId=invalid")]
    [InlineData("from=invalid")]
    [InlineData("to=invalid")]
    [InlineData("from=2026-10-29T00:00:00Z&to=2026-10-29T00:00:00Z")]
    [InlineData("from=2026-10-30T00:00:00Z&to=2026-10-29T00:00:00Z")]
    public async Task BestResultsBff_RejectsInvalidFiltersWithoutCallingUpstream(string query)
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) => throw new InvalidOperationException());
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("api/statistics/best-results?" + query)).StatusCode);
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)statistics).Calls);
    }

    [Fact]
    public async Task BestResultsHttpService_SurfacesSanitizedUpstreamFailures()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) =>
            throw new HttpRequestException("secret", null, HttpStatusCode.BadGateway));
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app);
        using var response = await client.GetAsync("api/statistics/best-results");
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync());
        await Assert.ThrowsAsync<HttpRequestException>(() => new StatisticsHttpService(client).GetBestResultsAsync());
    }

    [Theory]
    [InlineData(404, 404)]
    [InlineData(403, 403)]
    [InlineData(500, 502)]
    public async Task UpstreamFailures_ReturnSanitizedErrors(int upstreamStatus, int expectedStatus)
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) =>
            throw new VeloTime.Module.Statistics.Client.ApiException("secret", upstreamStatus, "secret upstream body", null!, null!));
        await using var app = await CreateAppAsync(statistics);
        using var client = CreateClient(app);
        using var response = await client.GetAsync("api/statistics/best-results");
        Assert.Equal(expectedStatus, (int)response.StatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync());
        await Assert.ThrowsAsync<HttpRequestException>(() => new StatisticsHttpService(client).GetBestResultsAsync());
    }

    [Fact]
    public async Task AntiforgeryHandler_RejectsOffOriginRequests()
    {
        using var handler = new BffAntiforgeryHandler(new Uri("https://webui.example/")) { InnerHandler = new HttpClientHandler() };
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.DeleteAsync("https://outside.example/api/profile/accounts/google"));
    }

    [Fact]
    public async Task InstallationUpdate_RejectsOrdinaryUser()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin?role=user");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"api/timing/installations/{ResourceId}", new InstallationView { Id = ResourceId })).StatusCode);
    }

    [Fact]
    public async Task AuthDebug_RequiresAuthentication()
    {
        await using var app = await CreateAppAsync(authDebug: PlatformServiceTests.TestProxy.Create<IAuthDebugService>((_, _) => new AuthDebugView()));
        using var client = CreateClient(app);
        using var response = await client.GetAsync("api/debug/auth/token");
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        var service = (PlatformServiceTests.TestProxy)(object)app.Services.GetRequiredService<IAuthDebugService>();
        Assert.Empty(service.Calls);
    }

    [Fact]
    public async Task AuthDebug_ReturnsNotFoundWhenUnavailable()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("api/debug/auth/token")).StatusCode);
        Assert.Null(await new AuthDebugHttpService(client).GetAccessTokenInfoAsync());
    }

    [Fact]
    public async Task AuthDebug_ReturnsTokenDetails()
    {
        var view = new AuthDebugView { HasAccessToken = true, Audiences = ["https://development.veloti.me"], RealmRoles = ["timing-admin"] };
        await using var app = await CreateAppAsync(authDebug: PlatformServiceTests.TestProxy.Create<IAuthDebugService>((_, _) => view));
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        var result = await new AuthDebugHttpService(client).GetAccessTokenInfoAsync();
        Assert.NotNull(result);
        Assert.Equal(["https://development.veloti.me"], result.Audiences);
        Assert.Equal(["timing-admin"], result.RealmRoles);
    }

    [Fact]
    public void AuthDebugService_DescribesAccessTokenClaims()
    {
        var token = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken("""
            {"iss":"https://keycloak/realms/velotime","aud":["https://development.veloti.me","account"],"azp":"velotime.webui",
             "scope":"openid velotime:all","exp":1893456000,"realm_access":{"roles":["velotime-admin","offline_access"]}}
            """);
        var view = VeloTime.WebUI.Mud.Services.AuthDebugService.Describe(token);
        Assert.True(view.HasAccessToken);
        Assert.Equal(["https://development.veloti.me", "account"], view.Audiences);
        Assert.Equal(["velotime-admin", "offline_access"], view.RealmRoles);
        Assert.Equal("https://keycloak/realms/velotime", view.Issuer);
        Assert.Equal("velotime.webui", view.AuthorizedParty);
        Assert.Equal("openid velotime:all", view.Scope);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), view.ExpiresAt);
    }

    /// <summary>Signs in a facility moderator: <c>entries.moderate</c> on one facility only.</summary>
    internal const string FacilityModeratorSignIn = "signin?grant=entries.moderate|facility|aaaaaaaa-0000-0000-0000-000000000001";

    private static async Task<WebApplication> CreateAppAsync(IStatisticsService? statistics = null, IStatisticsAdministrationService? administration = null, IInfrastructureAdministrationService? infrastructure = null, IAuthDebugService? authDebug = null,
        ITransponderManagementService? transponders = null, ITransponderOwnerService? owners = null,
        ITransponderStatusService? status = null, VeloTime.Module.Profiles.Client.IProfilesClient? profiles = null, IAdminLookupService? lookups = null,
        VeloTime.Module.Statistics.Client.IStatisticsClient? statisticsClient = null, Action<IServiceCollection>? configure = null,
        IExportService? export = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Critical);
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options => options.EventsType = typeof(TestCookieEvents));
        builder.Services.AddTransient<TestCookieEvents>();
        AddBffServices(builder.Services, statistics, administration, infrastructure, authDebug, transponders, owners, status, profiles, lookups);
        builder.Services.AddSingleton(export ?? PlatformServiceTests.TestProxy.Create<IExportService>((_, _) =>
            throw new NotSupportedException("Export calls require an explicit test response.")));
        if (statisticsClient is not null) builder.Services.AddSingleton(statisticsClient);
        configure?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapGet("/signin", async (HttpContext context) =>
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "rider"), new Claim(ClaimTypes.Name, "rider"),
                new Claim("iss", "https://issuer.test"), new Claim("sub", "rider"), new Claim("sid", "session")], "Cookies");
            if (context.Request.Query.TryGetValue("role", out var role))
                identity.AddClaim(new Claim("realm_access", System.Text.Json.JsonSerializer.Serialize(new { roles = new[] { role.ToString() } })));
            // Facility grants in the snapshot claim format: grant=entries.moderate|facility|{id} (repeatable).
            foreach (var grant in context.Request.Query["grant"])
                identity.AddClaim(new Claim(VeloTime.Module.Access.Interface.AccessClaims.ClaimType, grant!));
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.NoContent();
        });
        app.MapBffEndpoints();
        await app.StartAsync();
        return app;
    }

    /// <summary>BFF dependencies shared by fake-cookie and real OIDC callback hosts; authentication is configured by the caller.</summary>
    private static void AddBffServices(IServiceCollection services, IStatisticsService? statistics = null, IStatisticsAdministrationService? administration = null,
        IInfrastructureAdministrationService? infrastructure = null, IAuthDebugService? authDebug = null, ITransponderManagementService? transponders = null,
        ITransponderOwnerService? owners = null, ITransponderStatusService? status = null, VeloTime.Module.Profiles.Client.IProfilesClient? profiles = null,
        IAdminLookupService? lookups = null)
    {
        services.AddSingleton(profiles ?? PlatformServiceTests.TestProxy.Create<VeloTime.Module.Profiles.Client.IProfilesClient>((_, _) => throw new NotSupportedException("Profiles calls require an explicit response.")));
        services.AddAdministrationAuthorization();
        services.AddMemoryCache();
        services.AddFusionCache().AsHybridCache();
        services.AddSingleton<FusionCacheCircuitBreakerState>();
        services.AddSingleton<ICacheInvalidationOperations, FusionCacheInvalidationOperations>();
        WebUiCacheTestHost.Register(services);
        services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
        services.AddSingleton(status ?? PlatformServiceTests.TestProxy.Create<ITransponderStatusService>((_, _) =>
            throw new NotSupportedException("Status lookups require an explicit test response.")));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<ILoopHealthAdministrationService>((method, _) => method.Name switch
        {
            nameof(ILoopHealthAdministrationService.GetOverviewAsync) => new TimingContracts.LoopHealthOverview(DateTimeOffset.UnixEpoch, 3600, []),
            _ => throw new NotSupportedException("Loop health series require an explicit test response.")
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IDeadLetterService>((_, _) =>
            throw new NotSupportedException("Dead-letter calls require an explicit test response.")));
        services.AddSingleton(lookups ?? PlatformServiceTests.TestProxy.Create<IAdminLookupService>((_, _) =>
            throw new NotSupportedException("Admin lookups require an explicit test response.")));
        services.AddSingleton(owners ?? PlatformServiceTests.TestProxy.Create<ITransponderOwnerService>((_, _) =>
            throw new NotSupportedException("Owner lookups require an explicit test response.")));
        services.AddSingleton(statistics ?? PlatformServiceTests.TestProxy.Create<IStatisticsService>((_, _) =>
            throw new NotSupportedException("Statistics reads require an explicit test response.")));
        services.AddSingleton(administration ?? PlatformServiceTests.TestProxy.Create<IStatisticsAdministrationService>((method, _) => method.Name switch
        {
            nameof(IStatisticsAdministrationService.GetItemsAsync) => (IReadOnlyList<StatisticsItemDTO>)Array.Empty<StatisticsItemDTO>(),
            nameof(IStatisticsAdministrationService.GetConfigurationsAsync) => (IReadOnlyList<StatisticsConfigurationDTO>)Array.Empty<StatisticsConfigurationDTO>(),
            _ => null
        }));
        services.AddSingleton(transponders ?? PlatformServiceTests.TestProxy.Create<ITransponderManagementService>((method, _) => method.Name switch
        {
            nameof(ITransponderManagementService.GetTranspondersAsync) => new TimingContracts.TransponderPage([], 0),
            _ => null
        }));
        services.AddSingleton(infrastructure ?? PlatformServiceTests.TestProxy.Create<IInfrastructureAdministrationService>((method, arguments) => method.Name switch
        {
            nameof(IInfrastructureAdministrationService.GetFacilitiesAsync) => (IReadOnlyList<FacilitiesContracts.FacilityDTO>)Array.Empty<FacilitiesContracts.FacilityDTO>(),
            nameof(IInfrastructureAdministrationService.GetLayoutsAsync) => (IReadOnlyList<FacilitiesContracts.CourseLayoutDTO>)Array.Empty<FacilitiesContracts.CourseLayoutDTO>(),
            nameof(IInfrastructureAdministrationService.GetInstallationsAsync) => (IReadOnlyList<TimingContracts.InstallationDTO>)Array.Empty<TimingContracts.InstallationDTO>(),
            nameof(IInfrastructureAdministrationService.SaveFacilityAsync) => new FacilitiesContracts.FacilityDTO { Id = (Guid?)arguments[0] ?? ResourceId, Name = ((FacilitiesContracts.SaveFacilityRequest)arguments[1]!).Name },
            nameof(IInfrastructureAdministrationService.CreateLayoutAsync) => new FacilitiesContracts.CourseLayoutDTO { Id = ResourceId, FacilityId = (Guid)arguments[0]!, Segments = [] },
            nameof(IInfrastructureAdministrationService.GetLayoutHistoryAsync) => new FacilitiesContracts.CourseLayoutHistoryDTO { LayoutId = (Guid)arguments[1]!, Assignments = [], Revisions = [] },
            nameof(IInfrastructureAdministrationService.SetLayoutRevisionAsync) => new FacilitiesContracts.SetCourseLayoutRevisionResponse(Guid.NewGuid(), (Guid)arguments[1]!),
            nameof(IInfrastructureAdministrationService.SetLayoutAssignmentAsync) => new FacilitiesContracts.SetFacilityLayoutAssignmentResponse(Guid.NewGuid(),
                [new FacilitiesContracts.EffectiveIntervalDTO { ValidFromUtc = ((FacilitiesContracts.SetFacilityLayoutAssignmentRequest)arguments[2]!).ValidFromUtc, ValidToUtc = null }]),
            nameof(IInfrastructureAdministrationService.SaveInstallationAsync) => new TimingContracts.InstallationDTO
            {
                Id = (Guid?)arguments[0] ?? ResourceId, AgentId = ((TimingContracts.SaveInstallationRequest)arguments[1]!).AgentId,
                FacilityId = ((TimingContracts.SaveInstallationRequest)arguments[1]!).FacilityId ?? Guid.Empty,
                Description = ((TimingContracts.SaveInstallationRequest)arguments[1]!).Description,
                TimingSystem = new TimingContracts.TimingSystemDTO { Name = ((TimingContracts.SaveInstallationRequest)arguments[1]!).TimingSystem }
            },
            nameof(IInfrastructureAdministrationService.SaveTimingPointAsync) => new TimingContracts.TimingPointDTO
            {
                Id = (Guid?)arguments[1] ?? ResourceId, SystemId = ((TimingContracts.SaveTimingPointRequest)arguments[2]!).SystemId,
                Description = ((TimingContracts.SaveTimingPointRequest)arguments[2]!).Description
            },
            _ => null
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            nameof(IFacilityService.GetFacilitiesAsync) or nameof(IFacilityService.GetVisibleFacilitiesAsync) => Array.Empty<FacilityView>(),
            nameof(IFacilityService.GetFacilityLayoutsAsync) => Array.Empty<CourseLayoutView>(),
            nameof(IFacilityService.GetCourseLayoutDetailAsync) => new CourseLayoutDetailView { Id = ResourceId, Segments = [] },
            nameof(IFacilityService.GetInstallationsAsync) => new[] { new InstallationView { Id = ResourceId } },
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<ITimingService>((method, _) => method.Name switch
        {
            nameof(ITimingService.GetInstallationsAsync) => new[] { new InstallationView { Id = ResourceId } },
            nameof(ITimingService.GetInstallationAsync) => new InstallationView { Id = ResourceId },
            nameof(ITimingService.UpdateInstallationAsync) => null,
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IProfileService>((method, _) => method.Name switch
        {
            nameof(IProfileService.GetUsernameAsync) => "rider",
            nameof(IProfileService.GetLinkedAccountsAsync) => Array.Empty<LinkedAccountView>(),
            nameof(IProfileService.GetLinkAccountAsync) => "https://identity.example/link",
            nameof(IProfileService.DeleteLinkedAccountAsync) => null,
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(authDebug ?? PlatformServiceTests.TestProxy.Create<IAuthDebugService>((_, _) => null));
    }

    private static HttpClient CreateClient(WebApplication app, bool antiforgery = true, Uri? origin = null)
    {
        origin ??= new Uri("http://localhost/");
        var cookies = new CookieHandler { InnerHandler = app.GetTestServer().CreateHandler() };
        HttpMessageHandler handler = antiforgery ? new BffAntiforgeryHandler(origin) { InnerHandler = cookies } : cookies;
        return new HttpClient(handler) { BaseAddress = origin };
    }

    private sealed class CookieHandler : DelegatingHandler
    {
        private readonly CookieContainer cookies = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var cookieHeader = cookies.GetCookieHeader(request.RequestUri!);
            if (!string.IsNullOrEmpty(cookieHeader))
            {
                request.Headers.Add("Cookie", cookieHeader);
            }
            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var cookie in values)
                {
                    cookies.SetCookies(request.RequestUri!, cookie);
                }
            }

            return response;
        }
    }

    private sealed class TestCookieEvents() : CookieEvents(null!)
    {
        public override Task ValidatePrincipal(CookieValidatePrincipalContext context) => Task.CompletedTask;
    }
}