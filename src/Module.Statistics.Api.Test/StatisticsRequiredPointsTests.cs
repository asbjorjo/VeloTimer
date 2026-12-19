using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service;
using VeloTime.Module.Statistics.Storage;

namespace VeloTime.Module.Statistics.Api.Test;

public sealed class StatisticsRequiredPointsTests : IAsyncLifetime
{
    private readonly StatisticsApiFactory factory;
    private readonly LayoutReferences layouts = new();
    private readonly Guid[] points = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
    private HttpClient client = null!;
    private Guid itemId;
    private const string Root = "/api/statistics/admin/configurations";

    public StatisticsRequiredPointsTests()
    {
        factory = new StatisticsApiFactory { ConfigureAdditionalServices = services =>
        {
            services.AddSingleton<ICourseLayoutReferences>(layouts);
        }};
    }

    public async Task InitializeAsync()
    {
        client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        await factory.InitializeDatabaseAsync();
        SetLayout(points);
        var response = await client.PostAsJsonAsync("/api/statistics/admin/items", new SaveStatisticsItemRequest("Lap", "", 250));
        response.EnsureSuccessStatusCode();
        itemId = (await response.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.Id;
    }

    public async Task DisposeAsync() { client.Dispose(); await factory.DisposeAsync(); }

    private void SetLayout(Guid[] path, bool closed = false)
    {
        var vertices = closed ? path.Append(path[0]).ToArray() : path;
        layouts.Layout = new CourseLayoutDTO
        {
            Id = layouts.Id, FacilityId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            // Deliberately return unsorted segments: segment Order, not transport order, controls validation.
            Segments = vertices.Zip(vertices.Skip(1)).Select((pair, index) => new SegmentDTO
            {
                Id = Guid.NewGuid(), Order = index + 1,
                Start = new CoursePointDTO { Id = pair.First, Name = "start" },
                End = new CoursePointDTO { Id = pair.Second, Name = "end" }
            }).Reverse().ToArray()
        };
    }

    private SaveStatisticsConfigurationRequest Request(params Guid[] required) =>
        new(itemId, StatisticsConfigurationType.Simple, points[0], points[^1], null, null)
        { RequiredCoursePoints = new(layouts.Id, required) };

    private async Task<StatisticsConfigurationDTO> Create(SaveStatisticsConfigurationRequest request)
    {
        var response = await client.PostAsJsonAsync(Root, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;
    }

    [Fact]
    public async Task CourseLayoutDefinition_ModeAndConfigurationRules()
    {
        var root = "/api/statistics/admin/items";
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        using var nonAdmin = factory.CreateClient();
        var create = new SaveStatisticsItemRequest("Loop", "", 0) { DistanceMode = StatisticsDistanceMode.CourseLayout };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(root, create)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nonAdmin.PostAsJsonAsync(root, create)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(root, create with { Distance = 250 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(root, new SaveStatisticsItemRequest("Fixed", "", 0))).StatusCode);
        using var response = await client.PostAsJsonAsync(root, create);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var item = (await response.Content.ReadFromJsonAsync<StatisticsItemDTO>())!;
        Assert.Equal(StatisticsDistanceMode.CourseLayout, item.DistanceMode);
        Assert.Equal(0, item.Distance);
        using var update = await client.PutAsJsonAsync($"{root}/{item.Id}", new SaveStatisticsItemRequest("Loop updated", "", 0));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(StatisticsDistanceMode.CourseLayout, (await update.Content.ReadFromJsonAsync<StatisticsItemDTO>())!.DistanceMode);
        var simple = new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Simple, points[0], points[0], null, null);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, simple with { CoursePointEnd = points[1] })).StatusCode);
        var loop = await Create(simple);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, simple)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root,
            new SaveStatisticsConfigurationRequest(itemId, StatisticsConfigurationType.Multi, null, null, loop.Id, 2))).StatusCode);
    }

    [Fact]
    public async Task RoundTrip_PreserveNullOmitted_AndExplicitClear_InvalidateLoadedDefinitions()
    {
        var request = Request(points[1], points[3]);
        var config = await Create(request);
        Assert.Equal(new[] { points[1], points[3] }, config.RequiredCoursePoints!.CoursePointIds);
        var listed = await client.GetFromJsonAsync<List<StatisticsConfigurationDTO>>(Root);
        Assert.Equal(config.RequiredCoursePoints.CoursePointIds, Assert.Single(listed!).RequiredCoursePoints!.CoursePointIds);
        await using var scope = factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<StatisticsService>();
        Assert.Equal(new[] { points[1], points[3] }, Assert.Single(await service.GetStatisticsItemConfigByEndCoursePoint(points[^1])).RequiredCoursePointIds);
        var preserve = request with { RequiredCoursePoints = null };
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Root}/{config.Id}", preserve)).StatusCode);
        var raw = new { statisticsItemId = itemId, type = 0, coursePointStart = points[0], coursePointEnd = points[^1] };
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Root}/{config.Id}", raw)).StatusCode);
        var dependencies = await client.GetFromJsonAsync<VeloTime.Module.Common.DependencySummary>($"/api/statistics/references/coursepoints/{points[1]}/dependencies");
        Assert.Equal(1, dependencies!.Count);
        var clear = preserve with { RequiredCoursePoints = new(null, []) };
        var cleared = await client.PutAsJsonAsync($"{Root}/{config.Id}", clear);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await cleared.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.RequiredCoursePoints);
        await using var fresh = factory.Services.CreateAsyncScope();
        Assert.Empty(Assert.Single(await fresh.ServiceProvider.GetRequiredService<StatisticsService>()
            .GetStatisticsItemConfigByEndCoursePoint(points[^1])).RequiredCoursePointIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Results_NoLongerBlockStructuralRequirements_EachEditStartsANewVersion(bool dependentMulti)
    {
        var request = Request(points[1], points[3]);
        var config = await Create(request);
        var resultConfigId = config.Id;
        if (dependentMulti)
            resultConfigId = (await Create(new(itemId, StatisticsConfigurationType.Multi, null, null, config.Id, 2))).Id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            storage.Add(new StatisticsEntry
            {
                Id = Guid.NewGuid(),
                StatisticsItemKey = await storage.Set<StatisticsItem>().Where(i => i.Id == itemId).Select(i => i.Key).SingleAsync(),
                StatisticsItemConfigKey = await storage.Set<StatisticsItemConfig>().Where(c => c.Id == resultConfigId)
                    .Select(c => c.Key).SingleAsync(),
                TransponderId = Guid.NewGuid(), Facility = new() { Id = layouts.Layout!.FacilityId },
                TimeStart = DateTime.UtcNow.AddMinutes(-1), TimeEnd = DateTime.UtcNow,
                Duration = TimeSpan.FromMinutes(1), Speed = 250d / 60
            });
            await storage.SaveChangesAsync();
        }
        foreach (var allowed in new[] { request, request with { RequiredCoursePoints = null, MinDuration = TimeSpan.FromSeconds(1) } })
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Root}/{config.Id}", allowed)).StatusCode);
        // Replay-safe plan Phase 4: requirements are dated, so recorded results no longer block a change;
        // each one applies from its effective instant (now when omitted) and leaves earlier versions alone.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Root}/{config.Id}", request with { RequiredCoursePoints = new(null, []) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Root}/{config.Id}", Request(points[2]))).StatusCode);
        layouts.Id = Guid.NewGuid(); SetLayout(points);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Root}/{config.Id}", Request(points[1], points[3]))).StatusCode);
        var versions = (await client.GetFromJsonAsync<List<StatisticsConfigurationVersionDTO>>($"{Root}/{config.Id}/versions"))!;
        Assert.Null(versions[0].ValidFromUtc);
        Assert.Equal([points[1], points[3]], versions[0].RequiredCoursePoints!.CoursePointIds!);
        Assert.Null(versions[^1].ValidToUtc);
        Assert.Equal(layouts.Id, versions[^1].RequiredCoursePoints!.CourseLayoutId);
        for (var i = 1; i < versions.Count; i++) Assert.Equal(versions[i - 1].ValidToUtc, versions[i].ValidFromUtc);
    }

    [Fact]
    public async Task AnyMatch_RoundTripsIsPreservedAndChangesEveryVersionWithoutAnEffectiveDate()
    {
        var request = Request(points[1], points[3]) with
        {
            RequiredCoursePoints = new(layouts.Id, [points[1], points[3]]) { Match = StatisticsRequiredPointsMatch.Any }
        };
        var config = await Create(request);
        Assert.Equal(StatisticsRequiredPointsMatch.Any, config.RequiredCoursePoints!.Match);
        var listed = await client.GetFromJsonAsync<List<StatisticsConfigurationDTO>>(Root);
        Assert.Equal(StatisticsRequiredPointsMatch.Any, Assert.Single(listed!).RequiredCoursePoints!.Match);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<StatisticsService>();
            Assert.Equal(StatisticsRequiredPointsMatch.Any,
                Assert.Single(await service.GetStatisticsItemConfigByEndCoursePoint(points[^1])).RequiredCoursePointsMatch);
        }

        // Omitted requirements preserve the match along with the points.
        var preserved = await client.PutAsJsonAsync($"{Root}/{config.Id}", request with { RequiredCoursePoints = null, MinDuration = TimeSpan.FromSeconds(1) });
        Assert.Equal(HttpStatusCode.OK, preserved.StatusCode);
        Assert.Equal(StatisticsRequiredPointsMatch.Any, (await preserved.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.RequiredCoursePoints!.Match);

        // Changing only the match is a course-point change: without an effective date it applies to all history.
        var all = await client.PutAsJsonAsync($"{Root}/{config.Id}", Request(points[1], points[3]));
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Equal(StatisticsRequiredPointsMatch.All, (await all.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.RequiredCoursePoints!.Match);
        var versions = (await client.GetFromJsonAsync<List<StatisticsConfigurationVersionDTO>>($"{Root}/{config.Id}/versions"))!;
        Assert.All(versions, version => Assert.Equal(StatisticsRequiredPointsMatch.All, version.RequiredCoursePoints!.Match));

        // A match on cleared requirements is stored as All, so clearing then reselecting starts from All.
        var cleared = await client.PutAsJsonAsync($"{Root}/{config.Id}", request with
        {
            RequiredCoursePoints = new(null, []) { Match = StatisticsRequiredPointsMatch.Any }
        });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<StatisticsDbContext>();
            Assert.Equal(StatisticsRequiredPointsMatch.All, (await storage.Set<SimpleStatisticsItemConfig>().SingleAsync(c => c.Id == config.Id)).RequiredCoursePointsMatch);
        }

        var unknown = new
        {
            statisticsItemId = itemId, type = 0, coursePointStart = points[0], coursePointEnd = points[^1],
            requiredCoursePoints = new { courseLayoutId = layouts.Id, coursePointIds = new[] { points[1] }, match = 7 }
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, unknown)).StatusCode);
    }

    [Fact]
    public async Task InvalidShapesAndMultiRequirements_AreRejectedExplicitly()
    {
        var request = Request(points[1]);
        StatisticsRequiredCoursePoints[] invalid = [new(null, [points[1]]), new(Guid.Empty, [points[1]]),
            new(layouts.Id, null), new(layouts.Id, []), new(layouts.Id, [Guid.Empty]),
            new(layouts.Id, [points[0]]), new(layouts.Id, [points[^1]]), new(layouts.Id, [points[1], points[1]]),
            new(layouts.Id, [points[3], points[1]]), new(layouts.Id, [Guid.NewGuid()])];
        foreach (var requirements in invalid)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, request with { RequiredCoursePoints = requirements })).StatusCode);
        var parent = await Create(request);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root,
            new SaveStatisticsConfigurationRequest(itemId, StatisticsConfigurationType.Multi, null, null, parent.Id, 2)
            { RequiredCoursePoints = new(null, []) })).StatusCode);
    }

    [Fact]
    public async Task ClosedPath_AllowsOneWrapAndEqualEndpointsOneLap_RejectsReversedOrder()
    {
        SetLayout(points, closed: true);
        var request = Request(points[4], points[0]) with { CoursePointStart = points[3], CoursePointEnd = points[1] };
        await Create(request);
        await Create(Request(points[1], points[3], points[4]) with { CoursePointEnd = points[0] });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root,
            request with { RequiredCoursePoints = new(layouts.Id, [points[0], points[4]]) })).StatusCode);
    }

    [Fact]
    public async Task PreservedSnapshot_IsRevalidatedAndNeverReorderedOnSave()
    {
        var request = Request(points[1], points[3]);
        var config = await Create(request);
        SetLayout([points[0], points[3], points[2], points[1], points[4]]);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Root}/{config.Id}", request with { RequiredCoursePoints = null })).StatusCode);
        var stored = Assert.Single((await client.GetFromJsonAsync<List<StatisticsConfigurationDTO>>(Root))!);
        Assert.Equal(new[] { points[1], points[3] }, stored.RequiredCoursePoints!.CoursePointIds);
        SetLayout(points);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Root}/{config.Id}",
            request with { RequiredCoursePoints = null, CoursePointStart = points[2] })).StatusCode);
    }

    [Fact]
    public async Task InvalidOrMissingLayouts_AreRejected()
    {
        var request = Request(points[1]);
        layouts.Layout = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, request)).StatusCode);
        SetLayout(points); layouts.Layout = new CourseLayoutDTO { Id = layouts.Id, FacilityId = Guid.NewGuid(), Segments = layouts.Layout!.Segments };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, request)).StatusCode);
        SetLayout(points); layouts.Layout!.Segments.First().Order = layouts.Layout.Segments.Last().Order;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, request)).StatusCode);
        SetLayout(points); layouts.Layout!.Segments.First().Start = new CoursePointDTO { Id = Guid.NewGuid(), Name = "disconnected" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, request)).StatusCode);
        SetLayout([points[0], points[1], points[2], points[1], points[4]]);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, request)).StatusCode);
    }

    [Fact]
    public async Task IntermediatePoints_RoundTripArePreservedClearedAndNeverVersioned()
    {
        var mid = Guid.NewGuid();
        SaveStatisticsConfigurationRequest Plain() => Request() with { RequiredCoursePoints = null };
        var config = await Create(Plain() with { IntermediateCoursePointIds = [mid, points[^1]] });
        Assert.Equal(new[] { mid, points[^1] }, config.IntermediateCoursePointIds);
        var listed = Assert.Single((await client.GetFromJsonAsync<List<StatisticsConfigurationDTO>>(Root))!);
        Assert.Equal(new[] { mid, points[^1] }, listed.IntermediateCoursePointIds);
        var versionsBefore = (await client.GetFromJsonAsync<List<StatisticsConfigurationVersionDTO>>($"{Root}/{config.Id}/versions"))!;

        // Omitted preserves; a new list replaces without a new version (display only); an empty list clears.
        var preserved = await client.PutAsJsonAsync($"{Root}/{config.Id}", Plain());
        Assert.Equal(new[] { mid, points[^1] }, (await preserved.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.IntermediateCoursePointIds);
        var replaced = await client.PutAsJsonAsync($"{Root}/{config.Id}", Plain() with { IntermediateCoursePointIds = [points[2]] });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(new[] { points[2] }, (await replaced.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.IntermediateCoursePointIds);
        var versionsAfter = (await client.GetFromJsonAsync<List<StatisticsConfigurationVersionDTO>>($"{Root}/{config.Id}/versions"))!;
        Assert.Equal(versionsBefore.Select(version => version.Id), versionsAfter.Select(version => version.Id));
        var cleared = await client.PutAsJsonAsync($"{Root}/{config.Id}", Plain() with { IntermediateCoursePointIds = [] });
        Assert.Empty((await cleared.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.IntermediateCoursePointIds!);

        // Duplicates, empty IDs, points at another facility and Multi configurations are rejected.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Root}/{config.Id}", Plain() with { IntermediateCoursePointIds = [mid, mid] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Root}/{config.Id}", Plain() with { IntermediateCoursePointIds = [Guid.Empty] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root,
            new SaveStatisticsConfigurationRequest(itemId, StatisticsConfigurationType.Multi, null, null, config.Id, 2)
            { IntermediateCoursePointIds = [mid] })).StatusCode);
    }

    [Fact]
    public async Task SprintBreakdown_RoundTripsIsPreservedAndNeverVersioned()
    {
        SaveStatisticsConfigurationRequest Plain() => Request() with { RequiredCoursePoints = null };
        var mid = Guid.NewGuid();
        // The drop-off splits at the last intermediate point, so the switch needs one.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root, Plain() with { SprintBreakdown = true })).StatusCode);
        var config = await Create(Plain() with { SprintBreakdown = true, IntermediateCoursePointIds = [mid] });
        Assert.True(config.SprintBreakdown);
        Assert.True(Assert.Single((await client.GetFromJsonAsync<List<StatisticsConfigurationDTO>>(Root))!).SprintBreakdown);
        var versionsBefore = (await client.GetFromJsonAsync<List<StatisticsConfigurationVersionDTO>>($"{Root}/{config.Id}/versions"))!;

        // Omitted preserves; false switches it off without a new version (display only).
        var preserved = await client.PutAsJsonAsync($"{Root}/{config.Id}", Plain());
        Assert.True((await preserved.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.SprintBreakdown);
        var off = await client.PutAsJsonAsync($"{Root}/{config.Id}", Plain() with { SprintBreakdown = false });
        Assert.False((await off.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.SprintBreakdown);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Root}/{config.Id}",
            Plain() with { SprintBreakdown = true, IntermediateCoursePointIds = [] })).StatusCode);
        var versionsAfter = (await client.GetFromJsonAsync<List<StatisticsConfigurationVersionDTO>>($"{Root}/{config.Id}/versions"))!;
        Assert.Equal(versionsBefore.Select(version => version.Id), versionsAfter.Select(version => version.Id));

        // Multi configurations have none.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root,
            new SaveStatisticsConfigurationRequest(itemId, StatisticsConfigurationType.Multi, null, null, config.Id, 2)
            { SprintBreakdown = true })).StatusCode);
    }

    private sealed class LayoutReferences : ICourseLayoutReferences
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public CourseLayoutDTO? Layout { get; set; }
        public Task<CourseLayoutDTO?> GetLayoutAsync(Guid layoutId, CancellationToken cancellationToken) => Task.FromResult(Layout);
    }
}
