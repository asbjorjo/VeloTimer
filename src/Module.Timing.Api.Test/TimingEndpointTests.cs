using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Api.Test;

public sealed partial class TimingEndpointTests(TimingApiFactory factory) : IClassFixture<TimingApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("CreateTransponderOwnership")]
    [InlineData("UpdateTransponderOwnership")]
    [InlineData("EndTransponderOwnership")]
    [InlineData("DeleteTransponderOwnership")]
    [InlineData("EndMyTransponderOwnership")]
    [InlineData("DeleteMyTransponderOwnership")]
    [InlineData("DeleteManagedInstallation")]
    [InlineData("DeleteTimingPoint")]
    public async Task NoContentMutations_Declare204InOpenApi(string operationId)
    {
        using var client = factory.CreateClient();
        using var document = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var operation = Assert.Single(document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject())
            .Where(method => method.Value.TryGetProperty("operationId", out var id) && id.GetString() == operationId));
        var responses = operation.Value.GetProperty("responses");
        Assert.True(responses.TryGetProperty("204", out _));
        Assert.False(responses.TryGetProperty("200", out _));
    }

    [Fact]
    public async Task TransponderAdministration_UpdatesLabelAndProtectsDependencies()
    {
        using var client = factory.CreateClient();
        var created = await client.PostAsync("/api/timing/transponders?Type=ProChip&SystemId=106187718", null);
        var id = await created.Content.ReadFromJsonAsync<Guid>();
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/timing/transponders/{id}", new SaveTransponderRequest("Training"))).StatusCode);
        Assert.Equal("Training", (await client.GetFromJsonAsync<TransponderDTO>($"/api/timing/transponders/{id}"))!.Label);
        factory.References.Dependencies = 1;
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/timing/transponders/{id}")).StatusCode);
        factory.References.Dependencies = 0;
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/timing/transponders/{id}")).StatusCode);
    }

    [Fact]
    public async Task TransponderAdministration_ListsLatestPassingTimeAndNullWhenNeverSeen()
    {
        var older = new DateTime(2026, 4, 3, 2, 5, 0, DateTimeKind.Utc);
        var latest = older.AddMinutes(10);
        var seenId = Guid.NewGuid();
        var unseenId = Guid.NewGuid();
        using var client = factory.CreateClient();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
            var installation = new Installation { Id = Guid.NewGuid(), AgentId = "last-seen-test", TimingSystem = TimingSystem.MyLaps_X2 };
            var timingPoint = new TimingPoint
            {
                Id = Guid.NewGuid(), SystemId = "finish", InstallationId = installation.Id, Installation = installation, Description = "Finish"
            };
            var seen = new MylapsProChipTransponder { Id = seenId, SystemId = "106187718" };
            var unseen = new MylapsProChipTransponder { Id = unseenId, SystemId = "106187719" };
            storage.AddRange(installation, seen, unseen);
            storage.AddRange(
                new Passing { Id = Guid.NewGuid(), Time = older, Transponder = seen, TransponderId = seen.Id, TimingPoint = timingPoint, Installation = timingPoint.Installation, SourcePassingId = Guid.NewGuid(), TimingPointId = timingPoint.Id },
                new Passing { Id = Guid.NewGuid(), Time = latest, Transponder = seen, TransponderId = seen.Id, TimingPoint = timingPoint, Installation = timingPoint.Installation, SourcePassingId = Guid.NewGuid(), TimingPointId = timingPoint.Id });
            await storage.SaveChangesAsync();
        }

        var transponders = (await client.GetFromJsonAsync<TransponderPage>("/api/timing/transponders"))!.Items.Select(row => row.Transponder);

        Assert.Equal(new DateTimeOffset(latest), Assert.Single(transponders!, transponder => transponder.Id == seenId).LastSeen);
        Assert.Null(Assert.Single(transponders!, transponder => transponder.Id == unseenId).LastSeen);
    }

    [Fact]
    public async Task AgentOnboarding_IssuesCodesRevokesAndReactivates()
    {
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/timing/admin/installations",
            new SaveInstallationRequest(null, "onboarding-agent", "MyLaps_P3", "New venue"));
        var installation = (await created.Content.ReadFromJsonAsync<InstallationDTO>())!;
        Assert.Equal("Pending", installation.AgentStatus);
        var root = $"/api/timing/admin/installations/{installation.Id}";

        var code = (await (await client.PostAsync($"{root}/enrollment-code", null)).Content.ReadFromJsonAsync<EnrollmentCodeDTO>())!;
        Assert.Equal("onboarding-agent", code.AgentId);
        Assert.StartsWith("VT-", code.Code);
        var listed = Assert.Single((await client.GetFromJsonAsync<List<InstallationDTO>>("/api/timing/admin/installations"))!,
            i => i.Id == installation.Id);
        Assert.Equal(code.ExpiresAtUtc, listed.EnrollmentCodeExpiresAtUtc!.Value, TimeSpan.FromMilliseconds(1));

        var revoked = (await (await client.PostAsync($"{root}/revoke", null)).Content.ReadFromJsonAsync<InstallationDTO>())!;
        Assert.Equal("Revoked", revoked.AgentStatus);
        Assert.Null(Assert.Single((await client.GetFromJsonAsync<List<InstallationDTO>>("/api/timing/admin/installations"))!,
            i => i.Id == installation.Id).EnrollmentCodeExpiresAtUtc);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{root}/enrollment-code", null)).StatusCode);

        var reactivated = await client.PostAsync($"{root}/reactivate", null);
        Assert.Equal(HttpStatusCode.OK, reactivated.StatusCode);
        Assert.NotEqual(code.Code, (await reactivated.Content.ReadFromJsonAsync<EnrollmentCodeDTO>())!.Code);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{root}/reactivate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/timing/admin/installations/{Guid.NewGuid()}/enrollment-code", null)).StatusCode);
    }

    [Fact]
    public async Task AnUnknownTimingSystem_CanBeFilledInAfterTheAgentWasSeen()
    {
        using var client = factory.CreateClient();
        var request = new SaveInstallationRequest(null, "sensor-agent", "Unknown", "");
        var installation = (await (await client.PostAsJsonAsync("/api/timing/admin/installations", request)).Content.ReadFromJsonAsync<InstallationDTO>())!;
        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TimingDbContext>().Set<Installation>().Where(i => i.Id == installation.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.LastSeen, DateTime.UtcNow));
        var path = $"/api/timing/admin/installations/{installation.Id}";

        var saved = await client.PutAsJsonAsync(path, request with { TimingSystem = "AtmosphericSensor" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("AtmosphericSensor", (await saved.Content.ReadFromJsonAsync<InstallationDTO>())!.TimingSystem.Name);
        // A known system stays, and so does the agent ID.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(path, request with { TimingSystem = "MyLaps_X2" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(path, request with { TimingSystem = "Unknown" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PutAsJsonAsync(path, request with { TimingSystem = "AtmosphericSensor", AgentId = "other-agent" })).StatusCode);
    }

    [Fact]
    public async Task ManagedInstallationsAndPoints_SupportCrudAndBlockDependencies()
    {
        using var client = factory.CreateClient();
        var request = new SaveInstallationRequest(Guid.NewGuid(), "new-agent", "MyLaps_X2", "Finish installation");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<InstallationService>()
                .GetInstallationForAgent(request.AgentId));
        }
        var created = await client.PostAsJsonAsync("/api/timing/admin/installations", request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var installation = (await created.Content.ReadFromJsonAsync<InstallationDTO>())!;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(installation.Id, (await scope.ServiceProvider.GetRequiredService<InstallationService>()
                .GetInstallationForAgent(request.AgentId))?.Id);
        }
        var root = $"/api/timing/admin/installations/{installation.Id}";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<InstallationService>();
            Assert.Null(await service.GetTimingPoint(new Installation { Id = installation.Id, AgentId = request.AgentId }, "loop-1"));
        }
        var pointResponse = await client.PostAsJsonAsync($"{root}/points", new SaveTimingPointRequest("loop-1", "Finish"));
        Assert.Equal(HttpStatusCode.OK, pointResponse.StatusCode);
        var point = (await pointResponse.Content.ReadFromJsonAsync<TimingPointDTO>())!;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<InstallationService>();
            Assert.Equal(point.Id, (await service.GetTimingPoint(new Installation { Id = installation.Id, AgentId = request.AgentId }, "loop-1"))?.Id);
            Assert.Equal(installation.Id, (await service.GetInstallionForTimingPoint(point.Id)).Id);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"{root}/points", new SaveTimingPointRequest("loop-1", "Duplicate"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{root}/points/{point.Id}", new SaveTimingPointRequest("loop-1", "Updated"))).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<InstallationService>();
            Assert.Equal("Updated", (await service.GetTimingPoint(new Installation { Id = installation.Id, AgentId = request.AgentId }, "loop-1"))?.Description);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync(root)).StatusCode);
        factory.References.Dependencies = 1;
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{root}/points/{point.Id}")).StatusCode);
        // Passings stay where they were recorded: moving the installation starts a new dated assignment instead of conflicting.
        var moved = request with { FacilityId = Guid.NewGuid() };
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(root, moved)).StatusCode);
        var assignments = await client.GetFromJsonAsync<List<InstallationFacilityAssignmentDTO>>(
            $"/api/timing/installations/{installation.Id}/facility-assignments");
        Assert.Equal([request.FacilityId!.Value, moved.FacilityId!.Value], assignments!.Select(a => a.FacilityId));
        Assert.Equal(assignments[0].ValidToUtc, assignments[1].ValidFromUtc);
        Assert.Equal(0, assignments[1].ValidFromUtc!.Value.Ticks % TimeSpan.TicksPerMinute); // Undated moves start on a whole minute.
        Assert.Null(assignments[1].ValidToUtc);
        Assert.Contains(factory.Messages.FacilityChanges, c => c.InstallationId == installation.Id && c.FromUtc == assignments[1].ValidFromUtc);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(root, moved)).StatusCode); // No change, no new assignment.
        Assert.Equal(2, (await client.GetFromJsonAsync<List<InstallationFacilityAssignmentDTO>>(
            $"/api/timing/installations/{installation.Id}/facility-assignments"))!.Count);
        factory.References.Dependencies = 0;
        factory.References.Unavailable = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.DeleteAsync($"{root}/points/{point.Id}")).StatusCode);
        factory.References.Unavailable = false;
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{root}/points/{point.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(root, request with { AgentId = "renamed-agent", Description = "Updated" })).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<InstallationService>();
            Assert.Null(await service.GetInstallationForAgent(request.AgentId));
            Assert.Equal(installation.Id, (await service.GetInstallationForAgent("renamed-agent"))?.Id);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(root)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<InstallationService>();
            Assert.Null(await service.GetInstallationForAgent("renamed-agent"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetInstallionForTimingPoint(point.Id));
        }
    }

    [Fact]
    public async Task FacilityChange_AppliesFromADateOrToAllHistoryButNotInTheFuture()
    {
        using var client = factory.CreateClient();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var moved = new DateTime(2026, 6, 1, 8, 30, 0, DateTimeKind.Utc);
        var request = new SaveInstallationRequest(first, "dated-facility-agent", "MyLaps_X2", "");
        var installation = (await (await client.PostAsJsonAsync("/api/timing/admin/installations", request)).Content.ReadFromJsonAsync<InstallationDTO>())!;
        var root = $"/api/timing/admin/installations/{installation.Id}";
        async Task<(Guid, DateTime?, DateTime?)[]> History() => (await client.GetFromJsonAsync<List<InstallationFacilityAssignmentDTO>>(
            $"/api/timing/installations/{installation.Id}/facility-assignments"))!.Select(a => (a.FacilityId, a.ValidFromUtc, a.ValidToUtc)).ToArray();

        var future = request with { FacilityId = second, FacilityValidFromUtc = DateTime.UtcNow.AddHours(1) };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(root, future)).StatusCode);
        var both = request with { FacilityId = second, FacilityValidFromUtc = moved, FacilityAppliesToAllHistory = true };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(root, both)).StatusCode);
        Assert.Equal([(first, null, null)], await History());

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(root, request with { FacilityId = second, FacilityValidFromUtc = moved })).StatusCode);
        Assert.Equal([(first, null, moved), (second, moved, null)], await History());
        Assert.Contains(factory.Messages.FacilityChanges, c => c.InstallationId == installation.Id && c.FromUtc == moved);

        // The same facility from an earlier time corrects when it moved.
        var earlier = moved.AddDays(-7);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(root, request with { FacilityId = second, FacilityValidFromUtc = earlier })).StatusCode);
        Assert.Equal([(first, null, earlier), (second, earlier, null)], await History());

        // The replaced assignments must be the ones the user confirmed.
        var replaced = (await client.GetFromJsonAsync<List<InstallationFacilityAssignmentDTO>>($"/api/timing/installations/{installation.Id}/facility-assignments"))![0].Id;
        var allHistory = request with { FacilityId = second, FacilityAppliesToAllHistory = true };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(root, allHistory with { FacilityReplacedAssignmentIds = [] })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(root, allHistory with { FacilityReplacedAssignmentIds = [Guid.NewGuid()] })).StatusCode);
        Assert.Equal([(first, null, earlier), (second, earlier, null)], await History());
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(root, allHistory with { FacilityReplacedAssignmentIds = [replaced] })).StatusCode);
        Assert.Equal([(second, null, null)], await History());
        Assert.Contains(factory.Messages.FacilityChanges, c => c.InstallationId == installation.Id && c.FromUtc is null && c.ToUtc is null);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("facilities-admin")]
    [InlineData("statistics-admin")]
    public async Task InstallationMutations_RequireTimingRole(string role)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        var installation = new InstallationDTO { AgentId = "denied", Description = "Denied", TimingSystem = new TimingSystemDTO { Name = "Unknown" } };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/timing/installations", installation)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/timing/installations/{installation.Id}", installation)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/timing/installations/{installation.Id}")).StatusCode);
    }

    [Fact]
    public async Task OwnershipEndpoints_CompetingClaimsHaveOneWinner()
    {
        using var first = factory.CreateClient();
        using var second = factory.CreateClient();
        first.DefaultRequestHeaders.Add("X-Test-Role", "user");
        second.DefaultRequestHeaders.Add("X-Test-Role", "user");
        second.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        HttpResponseMessage[] responses;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            if (scope.ServiceProvider.GetRequiredService<TimingDbContext>().Database.IsNpgsql())
                responses = await Task.WhenAll(first.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("FF-87718")),
                    second.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("FF-87718")));
            else responses = [await first.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("FF-87718")),
                await second.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("FF-87718"))];
        }
        Assert.Single(responses.Where(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Single(responses.Where(response => response.StatusCode == HttpStatusCode.Conflict));
        foreach (var response in responses) response.Dispose();
    }

    [Fact]
    public async Task OwnershipEndpoints_IsolateUsersAndSupportEndAndDelete()
    {
        using var owner = factory.CreateClient();
        owner.DefaultRequestHeaders.Add("X-Test-Role", "user");
        var registered = await owner.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("FF-87718"));
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        var transponder = (await registered.Content.ReadFromJsonAsync<TransponderDTO>())!;
        var ownership = Assert.Single(transponder.Ownerships);
        Assert.Equal(TestAuthenticationHandler.DefaultOwnerId, ownership.OwnerId);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/timing/transponders")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/timing/admin/ownerships")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("FF-87718"))).StatusCode);
        Assert.NotNull(Assert.Single((await owner.GetFromJsonAsync<TransponderPage>("/api/timing/my/transponders"))!.Items).Ownership);

        using var other = factory.CreateClient();
        other.DefaultRequestHeaders.Add("X-Test-Role", "user");
        other.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        Assert.Empty((await other.GetFromJsonAsync<TransponderPage>("/api/timing/my/transponders"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/timing/my/ownerships/{ownership.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/timing/my/ownerships/{ownership.Id}/end", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("FF-87718"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/timing/my/ownerships/{ownership.Id}/end", null)).StatusCode);
        Assert.NotNull(Assert.Single((await owner.GetFromJsonAsync<TransponderPage>("/api/timing/my/transponders"))!.Items).Ownership!.OwnedTo);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/timing/my/ownerships/{ownership.Id}")).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<TransponderPage>("/api/timing/my/transponders"))!.Items);
        using var admin = factory.CreateClient();
        Assert.Equal(transponder.Id, Assert.Single((await admin.GetFromJsonAsync<TransponderPage>("/api/timing/transponders"))!.Items).Transponder.Id);
    }

    [Theory]
    [InlineData("user", HttpStatusCode.Forbidden)]
    [InlineData("facilities-admin", HttpStatusCode.Forbidden)]
    [InlineData("statistics-admin", HttpStatusCode.Forbidden)]
    [InlineData("timing-admin", HttpStatusCode.OK)]
    [InlineData("velotime-admin", HttpStatusCode.OK)]
    public async Task OwnershipAdministration_RequiresTimingRole(string role, HttpStatusCode status)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        Assert.Equal(status, (await client.GetAsync("/api/timing/admin/ownerships")).StatusCode);
    }

    [Fact]
    public async Task PersonalOwnership_RejectsAnonymousInvalidIdentityAndInvalidCodes()
    {
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/timing/my/transponders")).StatusCode);
        using var invalidSubject = factory.CreateClient();
        invalidSubject.DefaultRequestHeaders.Add("X-Test-Subject", "invalid");
        Assert.Equal(HttpStatusCode.Forbidden, (await invalidSubject.GetAsync("/api/timing/my/transponders")).StatusCode);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("invalid"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/timing/my/transponders", new ClaimTransponderRequest("CCC-00000"))).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<TransponderPage>("/api/timing/my/transponders"))!.Items);
    }

    [Fact]
    public async Task InstallationEndpoints_CreateReadUpdateAndDeleteInstallation()
    {
        using var client = factory.CreateClient();
        var installation = new InstallationDTO
        {
            AgentId = "agent-test",
            Description = "Test installation",
            TimingSystem = new TimingSystemDTO { Name = "Unknown" }
        };

        var createResponse = await client.PostAsJsonAsync("/api/timing/installations", installation);

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Assert.Equal($"/api/timing/installations/{installation.Id}", createResponse.Headers.Location?.OriginalString);

        var getResponse = await client.GetAsync($"/api/timing/installations/{installation.Id}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        installation.Description = "Updated installation";
        var updateResponse = await client.PutAsJsonAsync($"/api/timing/installations/{installation.Id}", installation);
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);

        var listResponse = await client.GetAsync("/api/timing/installations");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var installations = await listResponse.Content.ReadFromJsonAsync<List<InstallationDTO>>();
        Assert.Contains(installations!, item => item.Id == installation.Id && item.Description == "Updated installation");

        var deleteResponse = await client.DeleteAsync($"/api/timing/installations/{installation.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/timing/installations/{installation.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("/api/timing/installations")]
    [InlineData("/api/timing/installations/{0}")]
    [InlineData("/api/timing/installations/{0}/facility-assignments")]
    public async Task InstallationReads_RequireAuthenticationButNoPolicy(string template)
    {
        var installation = new InstallationDTO
        {
            AgentId = $"agent-read-{Guid.NewGuid():N}",
            Description = "Read installation",
            TimingSystem = new TimingSystemDTO { Name = "Unknown" }
        };
        using (var admin = factory.CreateClient())
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/timing/installations", installation)).StatusCode);
        var path = string.Format(template, installation.Id);

        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);

        // Any token is enough: a signed-in user without grants or a service account.
        using var user = factory.CreateClient();
        user.DefaultRequestHeaders.Add("X-Test-Role", "user");
        user.DefaultRequestHeaders.Add("X-Test-Subject", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task TransponderEndpoints_ReturnSuccessfulEmptyLists()
    {
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/timing/transponders")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/timing/transponders/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task TransponderCommands_ReturnExpectedClientErrors()
    {
        using var client = factory.CreateClient();

        var invalidRegistration = await client.PostAsync("/api/timing/transponders?Type=ProChip", content: null);
        Assert.Equal((HttpStatusCode)422, invalidRegistration.StatusCode);
        // Transponders are typed by chip, not decoder; IDs must be valid for the type.
        Assert.Equal((HttpStatusCode)422, (await client.PostAsync("/api/timing/transponders?Type=X2&SystemId=106187718", content: null)).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await client.PostAsync("/api/timing/transponders?Type=ProChip&SystemId=123456", content: null)).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await client.PostAsync("/api/timing/transponders?Type=ProChip&SystemLabel=AB-12345", content: null)).StatusCode);
        var byCode = await client.PostAsync("/api/timing/transponders?Type=ProChip&SystemLabel=HT-24423", content: null);
        Assert.Equal(HttpStatusCode.OK, byCode.StatusCode);
        Assert.Equal("106187719", (await client.GetFromJsonAsync<TransponderDTO>($"/api/timing/transponders/{await byCode.Content.ReadFromJsonAsync<Guid>()}"))!.SystemId);

        var registration = await client.PostAsync("/api/timing/transponders?Type=ProChip&SystemId=106187718", content: null);
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);
        var transponderId = await registration.Content.ReadFromJsonAsync<Guid>();

        var ownedFrom = DateTime.UtcNow.AddDays(-1);
        var ownerId = Guid.NewGuid();
        var ownership = new TransponderOwnership(ownerId, ownedFrom, ownedFrom.AddDays(2));
        var ownerResponse = await client.PostAsJsonAsync($"/api/timing/transponders/{transponderId}/owners", ownership);
        Assert.Equal(HttpStatusCode.OK, ownerResponse.StatusCode);

        var subsequentOwnership = new TransponderOwnership(ownerId, ownedFrom.AddDays(3), null);
        var subsequentOwnerResponse = await client.PostAsJsonAsync($"/api/timing/transponders/{transponderId}/owners", subsequentOwnership);
        Assert.Equal(HttpStatusCode.OK, subsequentOwnerResponse.StatusCode);

        var overlappingOwnership = new TransponderOwnership(Guid.NewGuid(), ownedFrom.AddDays(1), null);
        var conflictResponse = await client.PostAsJsonAsync($"/api/timing/transponders/{transponderId}/owners", overlappingOwnership);
        Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);

        var missingOwnerTarget = await client.PostAsJsonAsync($"/api/timing/transponders/{Guid.NewGuid()}/owners", ownership);
        Assert.Equal(HttpStatusCode.NotFound, missingOwnerTarget.StatusCode);
    }
}
