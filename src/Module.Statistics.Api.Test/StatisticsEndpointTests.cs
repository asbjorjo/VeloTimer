using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Service.DeviceData;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

public sealed class StatisticsEndpointTests(StatisticsApiFactory factory) : IClassFixture<StatisticsApiFactory>, IAsyncLifetime
{
    public Task InitializeAsync() => factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("facilities-admin", HttpStatusCode.OK)]
    [InlineData("timing-admin", HttpStatusCode.OK)]
    [InlineData("statistics-admin", HttpStatusCode.OK)]
    [InlineData("velotime-admin", HttpStatusCode.OK)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task DependencyReads_RequireAdministratorRole(string role, HttpStatusCode status)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        foreach (var kind in new[] { "facilities", "coursepoints", "transponders" })
            Assert.Equal(status, (await client.GetAsync($"/api/statistics/references/{kind}/{Guid.NewGuid()}/dependencies")).StatusCode);
    }

    [Theory]
    [InlineData("statistics-admin", HttpStatusCode.OK)]
    [InlineData("velotime-admin", HttpStatusCode.OK)]
    [InlineData("timing-admin", HttpStatusCode.Forbidden)]
    [InlineData("facilities-admin", HttpStatusCode.Forbidden)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task DefinitionEndpoints_EnforceModuleRole(string role, HttpStatusCode status)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        Assert.Equal(status, (await client.GetAsync("/api/statistics/admin/items")).StatusCode);
        Assert.Equal(status, (await client.GetAsync("/api/statistics/admin/configurations")).StatusCode);
    }

    [Fact]
    public async Task DefinitionEndpoints_ManageItemsSimpleAndMultiConfigurations()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        var created = await client.PostAsJsonAsync("/api/statistics/admin/items", new SaveStatisticsItemRequest("Lap", "250m lap", 250));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<StatisticsItemDTO>())!;
        var pointId = Guid.NewGuid();
        var simpleRequest = new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Simple, pointId, pointId, null, null);
        var simpleResponse = await client.PostAsJsonAsync("/api/statistics/admin/configurations", simpleRequest);
        Assert.Equal(HttpStatusCode.Created, simpleResponse.StatusCode);
        var simple = (await simpleResponse.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;
        var multiRequest = new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Multi, null, null, simple.Id, 2);
        var multiResponse = await client.PostAsJsonAsync("/api/statistics/admin/configurations", multiRequest);
        Assert.Equal(HttpStatusCode.Created, multiResponse.StatusCode);
        var multi = (await multiResponse.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/statistics/admin/items/{item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/statistics/admin/configurations/{simple.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/statistics/admin/configurations/{simple.Id}", multiRequest)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/statistics/admin/configurations", multiRequest with { ParentConfigId = multi.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/statistics/admin/configurations", multiRequest with { Repetitions = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/statistics/admin/items/{item.Id}", new SaveStatisticsItemRequest("Lap updated", "", 250))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/admin/configurations/{multi.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/admin/configurations/{simple.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/admin/items/{item.Id}")).StatusCode);
    }

    [Fact]
    public async Task ItemSport_ScopesTheCategoryKeepsUnlessChangedAndAChangeRecomputesAllHistory()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        var slug = "kilo-" + Guid.NewGuid().ToString("N")[..8];
        var created = await client.PostAsJsonAsync("/api/statistics/admin/items",
            new SaveStatisticsItemRequest("Kilo", "", 1000) { HallOfFameCategory = slug, Sport = "TrackCycling" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<StatisticsItemDTO>())!;
        Assert.Equal("TrackCycling", item.Sport);

        foreach (var invalid in new[] { "Curling", "trackcycling", "1" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/statistics/admin/items",
                new SaveStatisticsItemRequest("Other", "", 1000) { Sport = invalid })).StatusCode);
        // The category is unique per sport: another sport, or every sport, may use it too.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/statistics/admin/items",
            new SaveStatisticsItemRequest("Other", "", 1000) { HallOfFameCategory = slug, Sport = "TrackCycling" })).StatusCode);
        var skating = await client.PostAsJsonAsync("/api/statistics/admin/items",
            new SaveStatisticsItemRequest("Skating kilo", "", 1000) { HallOfFameCategory = slug, Sport = "LongTrackSkating" });
        Assert.Equal(HttpStatusCode.Created, skating.StatusCode);
        var everySport = await client.PostAsJsonAsync("/api/statistics/admin/items",
            new SaveStatisticsItemRequest("Any kilo", "", 1000) { HallOfFameCategory = slug });
        Assert.Equal(HttpStatusCode.Created, everySport.StatusCode);
        Assert.Null((await everySport.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.Sport);
        // Moving the item into a sport that already has the category conflicts.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/statistics/admin/items/{item.Id}",
            new SaveStatisticsItemRequest("Kilo", "", 1000) { Sport = "LongTrackSkating" })).StatusCode);

        // Omitted keeps the sport without recomputing; a change, or an empty string for every sport, recomputes all history.
        int Requests()
        {
            using var scope = factory.Services.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            return storage.Set<RecomputeJob>()
                .Where(job => job.CausationId == item.Id && job.Trigger == RecomputeJobTrigger.StatisticsConfiguration)
                .Count(job => storage.Set<RecomputeRequest>()
                    .Any(request => request.CausationId == job.Id && request.FromUtc == null && request.TransponderId == null));
        }
        var kept = await client.PutAsJsonAsync($"/api/statistics/admin/items/{item.Id}", new SaveStatisticsItemRequest("Kilo", "", 1000));
        Assert.Equal("TrackCycling", (await kept.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.Sport);
        Assert.Equal(0, Requests());
        var moved = await client.PutAsJsonAsync($"/api/statistics/admin/items/{item.Id}",
            new SaveStatisticsItemRequest("Kilo", "", 1000) { Sport = "Running" });
        Assert.Equal("Running", (await moved.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.Sport);
        Assert.Equal(1, Requests());
        var cleared = await client.PutAsJsonAsync($"/api/statistics/admin/items/{item.Id}",
            new SaveStatisticsItemRequest("Kilo", "", 1000) { Sport = "", HallOfFameCategory = "" });
        Assert.Null((await cleared.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.Sport);
        Assert.Equal(2, Requests());
    }

    [Fact]
    public async Task ItemHallOfFameCategory_IsAUniqueSlugKeptUnlessChangedAndNeverALapCategory()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        var slug = "flying-" + Guid.NewGuid().ToString("N")[..8];
        var created = await client.PostAsJsonAsync("/api/statistics/admin/items",
            new SaveStatisticsItemRequest("Flying", "", 200) { HallOfFameCategory = slug });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<StatisticsItemDTO>())!;
        Assert.Equal(slug, item.HallOfFameCategory);

        foreach (var invalid in new[] { "Flying", "lap", "laps", "-x", new string('a', 33) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/statistics/admin/items",
                new SaveStatisticsItemRequest("Other", "", 200) { HallOfFameCategory = invalid })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/statistics/admin/items",
            new SaveStatisticsItemRequest("Other", "", 200) { HallOfFameCategory = slug })).StatusCode);

        // Omitted keeps it, an empty string removes it.
        var kept = await client.PutAsJsonAsync($"/api/statistics/admin/items/{item.Id}", new SaveStatisticsItemRequest("Flying 200", "", 200));
        Assert.Equal(slug, (await kept.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.HallOfFameCategory);
        var cleared = await client.PutAsJsonAsync($"/api/statistics/admin/items/{item.Id}",
            new SaveStatisticsItemRequest("Flying 200", "", 200) { HallOfFameCategory = "" });
        Assert.Null((await cleared.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.HallOfFameCategory);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/admin/items/{item.Id}")).StatusCode);
    }

    [Fact]
    public async Task UpdatingStatisticsItemInvalidatesCachedSimpleAndMultiDefinitionsWithEmbeddedItemValues()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        var itemResponse = await client.PostAsJsonAsync(
            "/api/statistics/admin/items", new SaveStatisticsItemRequest("Original lap", "Original description", 250));
        Assert.Equal(HttpStatusCode.Created, itemResponse.StatusCode);
        var item = (await itemResponse.Content.ReadFromJsonAsync<StatisticsItemDTO>())!;
        var start = Guid.NewGuid();
        var end = Guid.NewGuid();
        var simpleResponse = await client.PostAsJsonAsync(
            "/api/statistics/admin/configurations",
            new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Simple, start, end, null, null));
        Assert.Equal(HttpStatusCode.Created, simpleResponse.StatusCode);
        var simple = (await simpleResponse.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;
        var multiResponse = await client.PostAsJsonAsync(
            "/api/statistics/admin/configurations",
            new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Multi, null, null, simple.Id, 3));
        Assert.Equal(HttpStatusCode.Created, multiResponse.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<StatisticsService>();
            Assert.Equal("Original lap",
                Assert.Single(await service.GetStatisticsItemConfigByEndCoursePoint(end)).StatisticsItem.Name);
            Assert.Equal("Original lap",
                Assert.Single(await service.GetMultiStatisticsItemConfigs(simple.Id)).StatisticsItem.Name);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"/api/statistics/admin/items/{item.Id}",
            new SaveStatisticsItemRequest("Updated lap", "Updated embedded description", 250))).StatusCode);

        await using var refreshed = factory.Services.CreateAsyncScope();
        var refreshedService = refreshed.ServiceProvider.GetRequiredService<StatisticsService>();
        var updatedSimple = Assert.Single(await refreshedService.GetStatisticsItemConfigByEndCoursePoint(end));
        var updatedMulti = Assert.Single(await refreshedService.GetMultiStatisticsItemConfigs(simple.Id));
        Assert.Equal("Updated lap", updatedSimple.StatisticsItem.Name);
        Assert.Equal("Updated embedded description", updatedSimple.StatisticsItem.Description);
        Assert.Equal("Updated lap", updatedMulti.StatisticsItem.Name);
        Assert.Equal("Updated embedded description", updatedMulti.StatisticsItem.Description);
    }

    [Fact]
    public async Task ConfigurationRelinksInvalidateOldAndNewSimpleEndAndMultiParentMemberships()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        var item = (await (await client.PostAsJsonAsync(
            "/api/statistics/admin/items", new SaveStatisticsItemRequest("Relink", "", 100)))
            .Content.ReadFromJsonAsync<StatisticsItemDTO>())!;
        var firstEnd = Guid.NewGuid();
        var secondEnd = Guid.NewGuid();
        async Task<StatisticsConfigurationDTO> CreateSimple(Guid end) =>
            (await (await client.PostAsJsonAsync(
                "/api/statistics/admin/configurations",
                new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Simple, Guid.NewGuid(), end, null, null)))
                .Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;

        var firstParent = await CreateSimple(firstEnd);
        var secondParent = await CreateSimple(secondEnd);
        var multi = (await (await client.PostAsJsonAsync(
            "/api/statistics/admin/configurations",
            new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Multi, null, null, firstParent.Id, 2)))
            .Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;

        async Task<(int SimpleA, int SimpleB, int MultiA, int MultiB)> ReadMembershipsAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<StatisticsService>();
            return (
                (await service.GetStatisticsItemConfigByEndCoursePoint(firstEnd)).Count(),
                (await service.GetStatisticsItemConfigByEndCoursePoint(secondEnd)).Count(),
                (await service.GetMultiStatisticsItemConfigs(firstParent.Id)).Count(),
                (await service.GetMultiStatisticsItemConfigs(secondParent.Id)).Count());
        }

        var initial = await ReadMembershipsAsync();
        Assert.Equal((1, 1, 1, 0), initial);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"/api/statistics/admin/configurations/{firstParent.Id}",
            new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Simple, Guid.NewGuid(), secondEnd, null, null))).StatusCode);
        var movedSimple = await ReadMembershipsAsync();
        Assert.Equal((0, 2, 1, 0), movedSimple);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"/api/statistics/admin/configurations/{multi.Id}",
            new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Multi, null, null, secondParent.Id, 2))).StatusCode);
        var movedMulti = await ReadMembershipsAsync();
        Assert.Equal((0, 2, 0, 1), movedMulti);

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.DeleteAsync($"/api/statistics/admin/configurations/{multi.Id}")).StatusCode);
        Assert.Equal((0, 2, 0, 0), await ReadMembershipsAsync());
    }

    [Fact]
    public async Task DefinitionEndpoints_VersionEditsAndPreserveRecordedResults()
    {
        var itemId = Guid.NewGuid();
        var configId = Guid.NewGuid();
        var pointId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            var item = new StatisticsItem { Id = itemId, Name = "Lap", Distance = 250 };
            var config = new SimpleStatisticsItemConfig { Id = configId, StatisticsItem = item, CoursePointStart = pointId, CoursePointEnd = pointId };
            storage.Add(new StatisticsEntry
            {
                Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemConfig = config, TransponderId = Guid.NewGuid(),
                Facility = new() { Id = Guid.NewGuid() }, TimeStart = DateTime.UtcNow.AddMinutes(-1), TimeEnd = DateTime.UtcNow,
                Duration = TimeSpan.FromMinutes(1), Speed = 250d / 60
            });
            await storage.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        // Definitions are dated versions: edits with results start a new version from now instead of conflicting.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/statistics/admin/items/{itemId}", new SaveStatisticsItemRequest("Lap", "", 500))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/statistics/admin/items/{itemId}", new SaveStatisticsItemRequest("Renamed", "", 250))).StatusCode);
        var update = new SaveStatisticsConfigurationRequest(itemId, StatisticsConfigurationType.Simple, Guid.NewGuid(), pointId, null, null);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/statistics/admin/configurations/{configId}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/statistics/admin/configurations/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/statistics/admin/configurations/{configId}")).StatusCode);
        await using var verification = factory.Services.CreateAsyncScope();
        Assert.Single(verification.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<StatisticsEntry>());
    }

    [Fact]
    public async Task ProfileEndpoints_AllowAuthenticatedReads()
    {
        var userId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new StatsProfile { UserId = userId, ProfileName = "Before" });
            await storage.SaveChangesAsync();
        }

        using var readClient = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync("/api/statistics/profiles")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await readClient.GetAsync($"/api/statistics/profiles/{userId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readClient.PutAsJsonAsync($"/api/statistics/profiles/{userId}", new UpdateStatsProfileRequest("Updated", true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await readClient.DeleteAsync($"/api/statistics/profiles/{userId}")).StatusCode);

        using var anonymousClient = factory.CreateClient();
        anonymousClient.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymousClient.GetAsync("/api/statistics/profiles")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymousClient.GetAsync($"/api/statistics/profiles/{userId}")).StatusCode);
    }

    [Theory]
    [InlineData("statistics-admin")]
    [InlineData("velotime-admin")]
    [InlineData("timing-admin,statistics-admin")]
    public async Task ProfileEndpoints_AllowStatisticsAdministratorsToManageProfiles(string roles)
    {
        var userId = Guid.NewGuid();
        using var writeClient = factory.CreateClient();
        writeClient.DefaultRequestHeaders.Add("X-Test-Role", roles);
        var request = new CreateStatsProfileRequest(userId, "Created", false);
        var createResponse = await writeClient.PostAsJsonAsync("/api/statistics/profiles", request);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Assert.Equal($"/api/statistics/profiles/{userId}", createResponse.Headers.Location?.OriginalString);
        Assert.Equal(new StatsProfileResponse(userId, "Created", false),
            await writeClient.GetFromJsonAsync<StatsProfileResponse>($"/api/statistics/profiles/{userId}"));
        Assert.Equal(HttpStatusCode.Conflict,
            (await writeClient.PostAsJsonAsync("/api/statistics/profiles", request)).StatusCode);

        var updateResponse = await writeClient.PutAsJsonAsync($"/api/statistics/profiles/{userId}", new UpdateStatsProfileRequest("Updated", true));
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        Assert.Equal(new StatsProfileResponse(userId, "Updated", true),
            await writeClient.GetFromJsonAsync<StatsProfileResponse>($"/api/statistics/profiles/{userId}"));
        Assert.Equal(HttpStatusCode.NoContent, (await writeClient.DeleteAsync($"/api/statistics/profiles/{userId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await writeClient.GetAsync($"/api/statistics/profiles/{userId}")).StatusCode);

        await using var verification = factory.Services.CreateAsyncScope();
        Assert.Empty(verification.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<StatsProfile>());
    }

    [Fact]
    public async Task DeleteStatsProfile_DeletesTheRidersDeviceRecordings()
    {
        var (rider, other) = (Guid.NewGuid(), Guid.NewGuid());
        var time = new DateTime(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);
        DeviceRecording Recording(Guid owner)
        {
            var recording = new DeviceRecording
            {
                Id = Guid.NewGuid(), UserId = owner, TimeStart = time, TimeEnd = time.AddSeconds(2), UploadedAt = time,
                ContentHash = new string('a', 64)
            };
            recording.Data = DeviceRecordingData.From(recording.Id, Enumerable.Range(0, 3)
                .Select(i => new DeviceRecord(time.AddSeconds(i), null, null, 150, null, null)).ToList());
            return recording;
        }
        var kept = Recording(other);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new StatsProfile { UserId = rider, ProfileName = "Rider" });
            storage.AddRange(Recording(rider), kept);
            storage.AddRange(new[] { rider, other }.Select(owner => new SessionPower
                { SessionId = Guid.NewGuid(), UserId = owner, TimeStart = time, TimeEnd = time.AddSeconds(2), ComputedAt = time }));
            await storage.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/statistics/profiles/{rider}")).StatusCode);

        await using var verification = factory.Services.CreateAsyncScope();
        var stored = verification.ServiceProvider.GetRequiredService<StatisticsDbContext>();
        Assert.Empty(stored.Set<StatsProfile>().Where(p => p.UserId == rider));
        Assert.Equal(kept.Id, Assert.Single(stored.Set<DeviceRecording>()).Id);
        var data = Assert.Single(stored.Set<DeviceRecordingData>());
        Assert.Equal(kept.Id, data.RecordingId);
        Assert.Equal(3, data.Records().Count);
        Assert.Equal(other, Assert.Single(stored.Set<SessionPower>()).UserId);
    }

    [Theory]
    [InlineData(null, false, false, HttpStatusCode.Forbidden)]
    [InlineData("user", false, false, HttpStatusCode.Forbidden)]
    [InlineData("timing-admin", false, false, HttpStatusCode.Forbidden)]
    [InlineData("facilities-admin", false, false, HttpStatusCode.Forbidden)]
    [InlineData(null, true, false, HttpStatusCode.Forbidden)]
    [InlineData(null, false, true, HttpStatusCode.Unauthorized)]
    public async Task ProfileEndpoints_RejectUnauthorizedMutations(
        string? role, bool writeScope, bool anonymous, HttpStatusCode expectedStatus)
    {
        var userId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new StatsProfile { UserId = userId, ProfileName = "Before", IsPublic = false });
            await storage.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        if (role is not null)
            client.DefaultRequestHeaders.Add("X-Test-Role", role);
        if (writeScope)
            client.DefaultRequestHeaders.Add("X-Test-Scope", "Statistics.Write");
        if (anonymous)
            client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");

        Assert.Equal(expectedStatus, (await client.PostAsJsonAsync("/api/statistics/profiles",
            new CreateStatsProfileRequest(Guid.NewGuid(), "Created"))).StatusCode);
        Assert.Equal(expectedStatus, (await client.PutAsJsonAsync($"/api/statistics/profiles/{userId}",
            new UpdateStatsProfileRequest("Updated", true))).StatusCode);
        Assert.Equal(expectedStatus, (await client.DeleteAsync($"/api/statistics/profiles/{userId}")).StatusCode);

        await using var verification = factory.Services.CreateAsyncScope();
        var profile = Assert.Single(verification.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<StatsProfile>());
        Assert.Equal(userId, profile.UserId);
        Assert.Equal("Before", profile.ProfileName);
        Assert.False(profile.IsPublic);
    }
}
