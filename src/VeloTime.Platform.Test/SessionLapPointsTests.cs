using System.Net;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Export;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Services;
using ExportWire = VeloTime.Module.Export.Client;
using Facilities = VeloTime.Module.Facilities.Client;
using Timing = VeloTime.Module.Timing.Client;

namespace VeloTime.Platform.Test;

/// <summary>The lap points of exported sessions (api/export-contract.md "Laps").</summary>
public sealed class SessionLapPointsTests
{
    private static readonly SessionLapPointView Line = new(Guid.NewGuid(), "Finish", true);
    private static readonly SessionLapPointView Red = new(Guid.NewGuid(), "Red", false);
    private static readonly SessionLapPointView Sprint = new(Guid.NewGuid(), "200 m", false);

    [Fact]
    public void Request_AsksForNothingWhenOnlyTheLapLineOrNothingIsChosen()
    {
        SessionLapPointView[] points = [Line, Red, Sprint];

        Assert.Empty(SessionLapPoints.Request(points, [Line.Id]));
        Assert.Equal([Red.Id], SessionLapPoints.Request(points, [Red.Id]));
        Assert.Equal([Line.Id, Sprint.Id], SessionLapPoints.Request(points, [Sprint.Id, Line.Id])); // course order
        Assert.Empty(SessionLapPoints.Request(points, []));
    }

    [Fact]
    public void Start_UsesTheSavedPointsThatCanBeChosenElseTheLapLine()
    {
        SessionLapPointView[] points = [Line, Red, Sprint];

        Assert.Equal([Line.Id], SessionLapPoints.Start(points, []));
        Assert.Equal([Red.Id, Sprint.Id], SessionLapPoints.Start(points, [Sprint.Id, Red.Id, Guid.NewGuid()]));
        Assert.Equal([Line.Id], SessionLapPoints.Start(points, [Guid.NewGuid()]));
    }

    [Fact]
    public async Task Service_ListsTheTimedPointsOfTheClosedLayoutsRunThen()
    {
        var at = new DateTimeOffset(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);
        DateTimeOffset? asked = null;
        Facilities.CoursePointDTO Point(string name, bool timed = true) => new() { Id = Guid.NewGuid(), Name = name, TimingPointId = timed ? Guid.NewGuid() : null };
        var (finish, red, untimed, green) = (Point("Finish"), Point("Red"), Point("100 m", false), Point("Green"));
        Facilities.CourseLayoutDTO Layout(bool inUse, params Facilities.CoursePointDTO[] route) => new()
        {
            Id = Guid.NewGuid(), InUse = inUse,
            // Out of order: the service sorts by Order.
            Segments = route.Zip(route.Skip(1)).Select((pair, order) => new Facilities.SegmentDTO
            {
                Id = Guid.NewGuid(), Order = order, Length = 50, Start = pair.First, End = pair.Second
            }).Reverse().ToList()
        };
        var facilities = PlatformServiceTests.TestProxy.Create<Facilities.IFacilitiesClient>((method, arguments) =>
        {
            if (method.Name != nameof(Facilities.IFacilitiesClient.ListFacilityLayoutsAsync)) throw new NotSupportedException(method.Name);
            asked = (DateTimeOffset?)arguments[1];
            return new List<Facilities.CourseLayoutDTO>
            {
                Layout(true, finish, red, untimed, green, finish),
                Layout(false, Point("Old"), Point("Older"), Point("Old")), // not run then
                Layout(true, Point("Start"), Point("End")), // open
            };
        });
        using var host = new WebUiCacheTestHost(facilities);
        var service = new FacilityService(facilities, PlatformServiceTests.TestProxy.Create<Timing.ITimingClient>((_, _) => throw new NotSupportedException()), host.Cache);

        var points = await service.GetLapPointsAsync(Guid.NewGuid(), at);

        Assert.Equal(at, asked);
        Assert.Equal([new(finish.Id, "Finish", true), new(red.Id, "Red", false), new(green.Id, "Green", false)], points);
    }
}

public sealed partial class WebUiBffTests
{
    private static readonly Guid LapRed = Guid.Parse("e0e0e0e0-0000-4000-8000-0000000000a1");
    private static readonly Guid LapFinish = Guid.Parse("e0e0e0e0-0000-4000-8000-0000000000a2");

    /// <summary>Four passings of 125 m, finish to red and red to finish.</summary>
    private static RiderSessionSamplesDTO LapSamples() => new(Enumerable.Range(0, 4).Select(i => new RiderSessionSampleDTO(
        ExportStart.AddSeconds(10 * i), ExportStart.AddSeconds(10 * (i + 1)), TimeSpan.FromSeconds(10), 125, 12.5, 250, null,
        i % 2 == 0 ? LapFinish : LapRed, i % 2 == 0 ? LapRed : LapFinish)).ToList(), Truncated: false);

    private static IRiderSessionService LapSessions() => PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, _) => method.Name switch
    {
        nameof(IRiderSessionService.GetAsync) => new RiderSessionDetailDTO(ExportSummary(), []),
        nameof(IRiderSessionService.GetSamplesAsync) => LapSamples(),
        _ => throw new NotSupportedException(method.Name)
    });

    [Fact]
    public async Task ExportLaps_DownloadsSplitAtTheAskedPointsAndRejectBadOnes()
    {
        await using var app = await CreateAppAsync(configure: services => services.AddSingleton(LapSessions()));
        using var client = CreateClient(app);
        await client.GetAsync("signin");
        async Task<string> Tcx(params Guid[] points) =>
            await client.GetStringAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "tcx", lapPoints: points));
        static int Laps(string tcx) => tcx.Split("<Lap ").Length - 1;

        Assert.Equal(2, Laps(await Tcx()));
        Assert.Equal(3, Laps(await Tcx(LapRed))); // finish to red, red to red, red to finish
        Assert.Equal(4, Laps(await Tcx(LapRed, LapFinish)));

        using var empty = await client.GetAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "fit", lapPoints: [Guid.Empty]));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        using var many = await client.GetAsync(RiderSessionRoutes.ActivityUrl(ExportSession, "fit",
            lapPoints: Enumerable.Range(0, SessionLapPoints.Maximum + 1).Select(_ => Guid.NewGuid()).ToList()));
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
    }

    [Fact]
    public async Task ExportLaps_SendUsesThePointsAndKeepsTheContentHash()
    {
        var queued = new List<QueueSessionExportRequest>();
        var export = PlatformServiceTests.TestProxy.Create<ExportWire.IExportClient>((method, args) => method.Name switch
        {
            nameof(ExportWire.IExportClient.QueueOwnSessionExportAsync) => Queued(Add(queued, (QueueSessionExportRequest)args[1]!)),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = new ExportService(export, LapSessions());

        await service.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null));
        await service.SendSessionAsync(ExportSession, new(ExportProviders.Strava, "Track session", null, LapPoints: [LapRed]));

        Assert.Equal(FitActivityWriter.Write(ExportActivityBuilder.Build(ExportSummary(), LapSamples(), lapPoints: [LapRed])), queued[1].File);
        Assert.NotEqual(queued[0].File, queued[1].File);
        Assert.Equal(queued[0].ContentHash, queued[1].ContentHash);
    }

    [Fact]
    public async Task ExportLaps_SavedPointsRoundTripThroughTheBff()
    {
        var saved = new Dictionary<Guid, IReadOnlyList<Guid>>();
        var client = PlatformServiceTests.TestProxy.Create<ExportWire.IExportClient>((method, args) => method.Name switch
        {
            nameof(ExportWire.IExportClient.ListOwnExportLapPointsAsync) =>
                saved.Select(choice => new ExportLapPointsDTO(choice.Key, choice.Value)).ToList(),
            nameof(ExportWire.IExportClient.SetOwnExportLapPointsAsync) => new ExportLapPointsDTO((Guid)args[0]!,
                saved[(Guid)args[0]!] = ((UpdateExportLapPointsRequest)args[1]!).CoursePointIds),
            _ => throw new NotSupportedException(method.Name)
        });
        await using var app = await CreateAppAsync(export: new ExportService(client, LapSessions()));
        using var http = CreateClient(app);
        using var anonymous = await http.GetAsync(ExportRoutes.LapPoints);
        Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
        await http.GetAsync("signin");
        var browser = new ExportHttpService(http);

        Assert.Equal([LapRed], (await browser.SaveLapPointsAsync(ResourceId, [LapRed])).CoursePointIds);
        var choice = Assert.Single(await browser.GetLapPointsAsync());
        Assert.Equal(ResourceId, choice.FacilityId);
        Assert.Equal([LapRed], choice.CoursePointIds);
        var invalid = await Assert.ThrowsAsync<ExportFailure>(() => browser.SaveLapPointsAsync(ResourceId, [Guid.Empty]));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task ExportLaps_PointsRoundTripThroughTheBffForSignedInUsersOnly()
    {
        var at = new DateTimeOffset(2026, 11, 28, 18, 0, 0, TimeSpan.FromHours(1));
        SessionLapPointView[] points = [new(LapFinish, "Finish", true), new(LapRed, "Red", false)];
        await using var app = await CreateAppAsync(configure: services => services.AddSingleton(
            PlatformServiceTests.TestProxy.Create<IFacilityService>((method, args) =>
                method.Name == nameof(IFacilityService.GetLapPointsAsync) && (DateTimeOffset)args[1]! == at
                    ? (IReadOnlyList<SessionLapPointView>)points : throw new NotSupportedException(method.Name))));
        using var client = CreateClient(app);
        using var anonymous = await client.GetAsync(SessionLapPoints.Url(ResourceId, at));
        Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);
        await client.GetAsync("signin");

        Assert.Equal(points, await new FacilityHttpService(client).GetLapPointsAsync(ResourceId, at));
    }
}
