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

    private static EffectiveIdSnapshot Run(Guid layout, int? fromDays, int? toDays) => new()
    {
        Id = layout,
        ValidFromUtc = fromDays is { } from ? Now.AddDays(from) : null,
        ValidToUtc = toDays is { } to ? Now.AddDays(to) : null,
    };

    [Fact]
    public void ActiveLayouts_AreThoseRunNow_ElseTheLastRun_ElseTheNextOne()
    {
        Guid old = Guid.NewGuid(), current = Guid.NewGuid(), other = Guid.NewGuid(), next = Guid.NewGuid();

        Assert.Equal([current], FacilityLookupSnapshots.ActiveLayouts([Run(old, null, -10), Run(current, -10, 5), Run(next, 5, null)], Now));
        Assert.Equal([current, other], FacilityLookupSnapshots.ActiveLayouts([Run(current, null, null), Run(other, -3, null)], Now));
        Assert.Equal([current], FacilityLookupSnapshots.ActiveLayouts([Run(old, -30, -20), Run(current, -20, -10)], Now));
        Assert.Equal([next], FacilityLookupSnapshots.ActiveLayouts([Run(old, 20, null), Run(next, 5, 20)], Now));
        Assert.Empty(FacilityLookupSnapshots.ActiveLayouts([], Now));
    }

    [Fact]
    public void Assignments_SurviveTheCacheSerializer()
    {
        var serializer = Microsoft.Extensions.Hosting.HostingExtensions.CreateModuleCacheSerializer();
        var layout = Guid.NewGuid();
        var cached = serializer.Deserialize<FacilityCourseMapSnapshot>(serializer.Serialize(
            new FacilityCourseMapSnapshot { Layouts = [Run(layout, -1, null)], TimedPoints = [Run(layout, null, 2)] }))!;

        Assert.Equal(layout, cached.Layouts[0].Id);
        Assert.Equal(Now.AddDays(-1), cached.Layouts[0].ValidFromUtc);
        Assert.Null(cached.Layouts[0].ValidToUtc);
        Assert.Equal(Now.AddDays(2), cached.TimedPoints[0].ValidToUtc);
    }

    [Fact]
    public async Task Map_ListsPins_AndTheOutlineOfTheLayoutRunNow()
    {
        Guid mapped = Guid.NewGuid(), unmapped = Guid.NewGuid(), current = Guid.NewGuid(), retired = Guid.NewGuid(), sprint = Guid.NewGuid();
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
            nameof(Facilities.IFacilitiesClient.ListFacilitiesAsync) => new List<Facilities.FacilityDTO>
            {
                new() { Id = mapped, Name = "Velodrome", TimeZone = "Europe/Oslo", Layouts = [current, retired], Latitude = 59.91, Longitude = 10.75 },
                new() { Id = unmapped, Name = "Arena", TimeZone = "Europe/Oslo", Layouts = [] },
            },
            nameof(Facilities.IFacilitiesClient.ListFacilityLayoutsAsync) => (Guid)arguments[0]! == mapped
                ? new List<Facilities.CourseLayoutDTO> { Layout(retired, true), Layout(current, true), Layout(sprint, false) }
                : new List<Facilities.CourseLayoutDTO>(),
            nameof(Facilities.IFacilitiesClient.GetFacilityCourseHistoryAsync) => new Facilities.FacilityCourseHistoryDTO
            {
                FacilityId = (Guid)arguments[0]!,
                Layouts = (Guid)arguments[0]! == mapped
                    ?
                    [
                        new() { LayoutId = retired, Assignments = [new() { ValidFromUtc = null, ValidToUtc = Now.AddDays(-7) }] },
                        new() { LayoutId = current, Assignments = [new() { ValidFromUtc = Now.AddDays(-7), ValidToUtc = null }] },
                        new() { LayoutId = sprint, Assignments = [new() { ValidFromUtc = Now.AddDays(-1), ValidToUtc = null }] },
                    ]
                    : [],
                Associations =
                [
                    new() { CoursePointId = finish.Id, TimingPointId = Guid.NewGuid(), ValidFromUtc = Now.AddDays(-7), ValidToUtc = null },
                    new() { CoursePointId = back.Id, TimingPointId = Guid.NewGuid(), ValidFromUtc = null, ValidToUtc = Now.AddDays(-7) },
                ],
            },
            _ => throw new NotSupportedException(method.Name)
        });
        var timing = PlatformServiceTests.TestProxy.Create<Timing.ITimingClient>((_, _) => throw new NotSupportedException());
        using var host = new WebUiCacheTestHost(facilities);
        var service = new FacilityService(facilities, timing, host.Cache, time: new FixedTime(Now));

        var map = await service.GetFacilityMapAsync();

        var velodrome = Assert.Single(map, facility => facility.Id == mapped);
        Assert.Equal([10.75, 59.91], velodrome.Position);
        // Both layouts run now; the retired one does not show. The unmapped one still gives its lap length.
        Assert.Equal(2, velodrome.Tracks.Count);
        var track = velodrome.Tracks[0];
        Assert.Equal(oval.Count, track.Outline!.Length);
        Assert.True(track.Closed);
        Assert.Equal(["Finish", "Back"], track.Segments.Select(segment => segment.StartName));
        Assert.Null(velodrome.Tracks[1].Outline);
        Assert.Equal(2, velodrome.Tracks[1].Segments.Count);
        Assert.Equal([250.0], velodrome.LapLengths);
        Assert.Equal(2, velodrome.OutlineOverlay().Lines.Count);
        // Finish has a timing loop now; Back lost its loop a week ago.
        Assert.True(track.Segments[0].StartTimed);
        Assert.False(track.Segments[0].EndTimed);
        // Live riders go on the layout with an outline, told apart by its id; Website is in effect here.
        var live = velodrome.Live()!;
        Assert.Equal(mapped, live.Id);
        var ridden = Assert.Single(live.Tracks);
        Assert.Equal((current, true, 250.0), (ridden.Id, ridden.Closed, ridden.Lap));
        Assert.Equal([(finish.Id, 0.0, true), (back.Id, 125.0, false)], ridden.Points.Select(point => (point.Id, point.At, point.Timed)));
        Assert.Null(new FacilityMapView { Id = mapped, WebsiteOff = true, Tracks = velodrome.Tracks }.Live());
        var arena = Assert.Single(map, facility => facility.Id == unmapped);
        Assert.Null(arena.Position);
        Assert.Null(arena.Live());
        Assert.Empty(arena.Tracks);
    }

    [Fact]
    public void FacilitiesPage_BelongsToTheResultsArea() =>
        Assert.Equal(AppArea.Results, AppAreas.FromPath("facilities"));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
