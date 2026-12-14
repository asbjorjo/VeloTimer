using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.WebUI.Mud.Client.Layout;
using VeloTime.WebUI.Mud.Client.Maps;
using VeloTime.WebUI.Mud.Services;
using Facilities = VeloTime.Module.Facilities.Client;
using Timing = VeloTime.Module.Timing.Client;

namespace VeloTime.Platform.Test;

/// <summary>The public facility map (docs/track-map-plan.md, phase 3).</summary>
public sealed class FacilityMapTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static LayoutAssignmentSnapshot Run(Guid layout, int? fromDays, int? toDays) => new()
    {
        LayoutId = layout,
        ValidFromUtc = fromDays is { } from ? Now.AddDays(from) : null,
        ValidToUtc = toDays is { } to ? Now.AddDays(to) : null,
    };

    [Fact]
    public void ActiveLayout_IsTheOneRunNow_ElseTheLastRun_ElseTheNextOne()
    {
        Guid old = Guid.NewGuid(), current = Guid.NewGuid(), next = Guid.NewGuid();

        Assert.Equal(current, FacilityLookupSnapshots.ActiveLayout([Run(old, null, -10), Run(current, -10, 5), Run(next, 5, null)], Now));
        Assert.Equal(current, FacilityLookupSnapshots.ActiveLayout([Run(current, null, null)], Now));
        Assert.Equal(current, FacilityLookupSnapshots.ActiveLayout([Run(old, -30, -20), Run(current, -20, -10)], Now));
        Assert.Equal(next, FacilityLookupSnapshots.ActiveLayout([Run(old, 20, null), Run(next, 5, 20)], Now));
        Assert.Null(FacilityLookupSnapshots.ActiveLayout([], Now));
    }

    [Fact]
    public void Assignments_SurviveTheCacheSerializer()
    {
        var serializer = Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer();
        var layout = Guid.NewGuid();
        var cached = serializer.Deserialize<LayoutAssignmentSnapshot[]>(serializer.Serialize(new[] { Run(layout, -1, null) }))!;

        Assert.Equal(layout, cached[0].LayoutId);
        Assert.Equal(Now.AddDays(-1), cached[0].ValidFromUtc);
        Assert.Null(cached[0].ValidToUtc);
    }

    [Fact]
    public async Task Map_ListsPins_AndTheOutlineOfTheLayoutRunNow()
    {
        Guid mapped = Guid.NewGuid(), unmapped = Guid.NewGuid(), current = Guid.NewGuid(), retired = Guid.NewGuid();
        var finish = new Facilities.CoursePointDTO { Id = Guid.NewGuid(), Name = "Finish" };
        var back = new Facilities.CoursePointDTO { Id = Guid.NewGuid(), Name = "Back" };
        var oval = LayoutOutlineBuilder.Oval(10.75, 59.91, 30, 25, 250, 0);
        Facilities.CourseLayoutDTO Layout(Guid id, bool outline) => new()
        {
            Id = id, FacilityId = mapped,
            Segments =
            [
                new() { Id = Guid.NewGuid(), Order = 1, Length = 125, Start = finish, End = back },
                new() { Id = Guid.NewGuid(), Order = 2, Length = 125, Start = back, End = finish }
            ],
            Outline = outline ? oval.Select(point => (ICollection<double>)point.ToList()).ToList() : null,
        };
        var facilities = PlatformServiceTests.TestProxy.Create<Facilities.IFacilitiesClient>((method, arguments) => method.Name switch
        {
            nameof(Facilities.IFacilitiesClient.FacilityAllAsync) => new List<Facilities.FacilityDTO>
            {
                new() { Id = mapped, Name = "Velodrome", TimeZone = "Europe/Oslo", Layouts = [current, retired], Latitude = 59.91, Longitude = 10.75 },
                new() { Id = unmapped, Name = "Arena", TimeZone = "Europe/Oslo", Layouts = [] },
            },
            nameof(Facilities.IFacilitiesClient.LayoutsAllAsync) => (Guid)arguments[0]! == mapped
                ? new List<Facilities.CourseLayoutDTO> { Layout(retired, false), Layout(current, true) }
                : new List<Facilities.CourseLayoutDTO>(),
            nameof(Facilities.IFacilitiesClient.GetFacilityCourseHistoryAsync) => new Facilities.FacilityCourseHistoryDTO
            {
                FacilityId = (Guid)arguments[0]!,
                Layouts = (Guid)arguments[0]! == mapped
                    ?
                    [
                        new() { LayoutId = retired, Assignments = [new() { ValidFromUtc = null, ValidToUtc = Now.AddDays(-7) }] },
                        new() { LayoutId = current, Assignments = [new() { ValidFromUtc = Now.AddDays(-7), ValidToUtc = null }] },
                    ]
                    : [],
            },
            _ => throw new NotSupportedException(method.Name)
        });
        var timing = PlatformServiceTests.TestProxy.Create<Timing.ITimingClient>((_, _) => throw new NotSupportedException());
        using var host = new WebUiCacheTestHost(facilities);
        var service = new FacilityService(facilities, timing, host.Cache, time: new FixedTime(Now));

        var map = await service.GetFacilityMapAsync();

        var velodrome = Assert.Single(map, facility => facility.Id == mapped);
        Assert.Equal([10.75, 59.91], velodrome.Position);
        Assert.Equal(oval.Count, velodrome.Outline!.Length);
        Assert.True(velodrome.Closed);
        Assert.Equal(["Finish", "Back"], velodrome.Segments.Select(segment => segment.StartName));
        Assert.Equal(2, velodrome.OutlineOverlay().Lines.Count);
        var arena = Assert.Single(map, facility => facility.Id == unmapped);
        Assert.Null(arena.Position);
        Assert.Null(arena.Outline);
        Assert.Empty(arena.Segments);
    }

    [Fact]
    public void FacilitiesPage_BelongsToTheResultsArea() =>
        Assert.Equal(AppArea.Results, AppAreas.FromPath("facilities"));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
