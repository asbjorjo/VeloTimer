using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;
using VeloTime.WebUI.Mud.Client.ViewModel;
using DetailPage = VeloTime.WebUI.Mud.Client.Pages.Sessions.Detail;
using ListPage = VeloTime.WebUI.Mud.Client.Pages.Sessions.Index;

namespace VeloTime.Platform.Test;

public sealed class RiderSessionRenderingTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);
    private static readonly Guid SessionId = Guid.Parse("5e55e55e-0000-4000-8000-000000000001");
    private static readonly Guid FacilityId = Guid.Parse("5e55e55e-0000-4000-8000-000000000002");
    private static readonly Guid Lap = Guid.Parse("5e55e55e-0000-4000-8000-000000000003");
    private static readonly Guid Kilometre = Guid.Parse("5e55e55e-0000-4000-8000-000000000004");

    [Fact]
    public async Task Detail_RendersTilesBestsAndBothCharts()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false));

        Assert.Contains("Arena", html);
        Assert.Contains("Speed over the session", html);
        Assert.Contains("data-chart=\"speed\"", html);
        Assert.Contains("Time per attempt", html);
        Assert.Contains("data-chart=\"item-times-set-1\"", html);
        Assert.Contains("0:17.500", html);
        Assert.Contains("Only the first 50,000 readings", html);
        Assert.DoesNotContain("Nothing to chart", html);
        Assert.Contains(">PB<", html);
        Assert.Contains("0.600 s faster", html);
        Assert.Contains("±0.354 s (0:17.750)", html); // two valid laps: 17.5 s and 18 s
        Assert.Contains("Fastest flying 500 m", html);
        Assert.Contains("data-list=\"sets\"", html);
        Assert.Contains("class=\"vt-set-toggle\" aria-expanded=\"true\"", html); // a single set opens by itself
        Assert.Contains("data-entries=\"set-1\"", html);
        Assert.Contains("data-chart-switch=\"set-1\"", html);
        Assert.DoesNotContain("data-chart=\"speed-set-1\"", html); // time per attempt is the default
        Assert.DoesNotContain("data-entries=\"session\"", html);
        Assert.Contains("Fastest flying 1,000 m", html);
        Assert.Contains("data-testid=\"passings-toggle\"", html); // every result in a set opens to its passings
        Assert.Contains("Show passings", html);
        Assert.Contains($"href=\"api/me/sessions/{SessionId:D}/entries.csv\"", html);
        Assert.Contains($"href=\"api/me/sessions/{SessionId:D}/activity.fit\"", html);
        Assert.Contains($"href=\"api/me/sessions/{SessionId:D}/activity.tcx\"", html);
        Assert.Contains("download", html);
        Assert.Contains("<svg", html);
    }

    [Fact]
    public async Task Detail_ShowsSampleFailureWithoutLosingResults()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: true));

        Assert.Contains("The speed data could not be loaded.", html);
        Assert.Contains("data-entries=\"session\"", html); // without sets the results show for the whole session
        Assert.Contains("Time per attempt", html);
        Assert.Contains("0:17.500", html);
    }

    [Fact]
    public async Task Detail_ShowsSetsClosedWhenThereAreSeveral()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, breakAfter: 30));

        Assert.Contains("data-set=\"2\"", html);
        Assert.Contains("aria-expanded=\"false\"", html);
        Assert.DoesNotContain("class=\"vt-set-toggle\" aria-expanded=\"true\"", html);
        Assert.DoesNotContain("data-table=\"entries\"", html);
        Assert.DoesNotContain("data-chart=\"speed-set-", html);
        Assert.Contains("0:17.500", html); // set bests still show on the closed row
    }

    [Fact]
    public async Task Detail_SaysWhichPartOfTheSessionStaysOffLeaderboardsAndWhy()
    {
        Assert.DoesNotContain("session-exclusions", await Render(samplesFail: false));

        // A race from twenty minutes in, past the end of the session: only the part ridden shows.
        var race = new SessionLeaderboardExclusionDTO(LeaderboardExclusionKind.Race, "Winter Cup", Start.AddMinutes(20), Start.AddHours(3));
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, exclusions: [race]));
        Assert.Contains("Some times in this session do not count on leaderboards.", html);
        Assert.Matches(@"<strong>Race</strong>: Winter Cup \(5:20\sPM – 5:30\sPM\)", html);
        Assert.Matches("exclusion-badge[^>]*>Race<", html);

        // The whole session: no times to name. A derny period shows the derny symbol once, with why it does not count.
        var derny = new SessionLeaderboardExclusionDTO(LeaderboardExclusionKind.Derny, "Derny night", Start.AddHours(-1), Start.AddHours(3));
        html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, exclusions: [derny]));
        Assert.Contains("Times in this session do not count on leaderboards.", html);
        Assert.Contains("<strong>Derny</strong>: Derny night</li>", html);
        Assert.DoesNotContain("exclusion-badge", html);
        Assert.Matches("aria-label=\"Derny\" title=\"Ridden during a derny session. Not counted on leaderboards.\" data-testid=\"derny-badge\"><svg", html);
        Assert.DoesNotMatch("</svg></span>\\s*<span class=\"vt-badge vt-badge-derny", html);
    }

    [Fact]
    public async Task List_RendersSessionsAndTheTrendForTheFirstSavedItem()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, list: true));

        Assert.Contains("My sessions", html);
        Assert.Contains("Arena", html);
        Assert.Contains($"sessions/{SessionId:D}", html);
        Assert.Contains("Trend across sessions", html);
        Assert.Contains("data-chart=\"trend\"", html);
        Assert.Contains("<svg", html);
        Assert.Contains("1 km", html); // the saved item comes first
        Assert.DoesNotContain("drop-off-trend", html); // no configuration of the item has the sprint breakdown on
    }

    [Fact]
    public async Task List_ShowsTheDropOffTrendWhenTheItemHasOne()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, list: true, dropOff: true));

        Assert.Contains("data-testid=\"drop-off-trend\"", html);
        Assert.Contains("data-chart=\"drop-off\"", html);
        Assert.Contains("Drop-off trend", html);
        Assert.Contains("in percent per session", html);
    }

    [Fact]
    public async Task Detail_StartsWithTheSavedLapPointsAndSavesAnotherChoice()
    {
        var points = new SessionLapPointView[] { new(Guid.NewGuid(), "Finish", true), new(Guid.NewGuid(), "Red", false) };
        var saved = new Dictionary<Guid, IReadOnlyList<Guid>> { [FacilityId] = [points[1].Id], [Guid.NewGuid()] = [points[0].Id] };
        async Task<string> Page(Guid? rider = null, string[]? clicks = null) =>
            System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, lapPoints: () => points, savedLaps: saved, rider: rider, clicks: clicks));

        var html = await Page();
        Assert.Contains($"activity.fit?lap={points[1].Id:D}", html);
        Assert.Contains("data-testid=\"export-lap-points-saved\"", html);
        Assert.DoesNotContain("data-testid=\"export-lap-points-save\"", html);

        // Coaches start at the lap line and have nothing to save.
        var coached = await Page(rider: Guid.NewGuid());
        Assert.DoesNotContain("activity.fit?lap=", coached);
        Assert.DoesNotContain("export-lap-points-save", coached);

        // A saved point this session doesn't time stays saved until the rider replaces it, and the page says so.
        var gone = Guid.NewGuid();
        saved[FacilityId] = [points[1].Id, gone];
        var hidden = await Page();
        Assert.Contains($"activity.fit?lap={points[1].Id:D}\"", hidden);
        Assert.Contains("export-lap-points-hidden", hidden);
        Assert.DoesNotContain("data-testid=\"export-lap-points-saved\"", hidden);
        saved[FacilityId] = [gone];
        Assert.Contains("export-lap-points-hidden", await Page());
        // Saved at a session of another layout; here it is the lap line, so there is nothing to save (saving would remove it).
        saved[FacilityId] = [points[0].Id];
        var line = await Page();
        Assert.DoesNotContain("data-testid=\"export-lap-points-save\"", line);
        Assert.Contains("data-testid=\"export-lap-points-saved\"", line);
        saved[FacilityId] = [points[1].Id];
        Assert.DoesNotContain("export-lap-points-hidden", await Page());

        // Unreadable: the rider learns the lap line is not their choice.
        Assert.Contains("export-lap-points-unread", await Render(samplesFail: false, lapPoints: () => points));
        Assert.DoesNotContain("export-lap-points-unread", await Render(samplesFail: false, lapPoints: () => points, rider: Guid.NewGuid()));

        // Red off: only the lap line's default is left, which replaces the saved choice once saved.
        Assert.Contains("data-testid=\"export-lap-points-save\"", await Page(clicks: ["lap-point-Red"]));
        Assert.Equal([points[1].Id], saved[FacilityId]);
        var cleared = await Page(clicks: ["lap-point-Red", "export-lap-points-save"]);
        Assert.Contains("start at the lap line again", cleared);
        Assert.Empty(saved[FacilityId]);
    }

    [Fact]
    public async Task Detail_OffersTheLapPointsWithTheLapLineChosen()
    {
        var points = new SessionLapPointView[] { new(Guid.NewGuid(), "Finish", true), new(Guid.NewGuid(), "Red", false) };
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, lapPoints: () => points));

        Assert.Contains("data-testid=\"export-lap-points\"", html);
        Assert.Contains("Finish (lap line)", html);
        Assert.Contains("Red", html);
        // The default asks for nothing.
        Assert.Contains($"href=\"api/me/sessions/{SessionId:D}/activity.fit\"", html);

        Assert.DoesNotContain("export-lap-points", await Render(samplesFail: false, lapPoints: () => points[..1]));
        // Without a timed lap line the page doesn't say laps start there.
        var noLine = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, lapPoints: () => [points[0] with { IsLapLine = false }, points[1]]));
        Assert.Contains("The lap line is not timed here", noLine);
        Assert.DoesNotContain("so laps start at the lap line", noLine);
        var failed = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, lapPoints: () => throw new TimeoutException()));
        Assert.DoesNotContain("export-lap-points", failed);
        Assert.Contains("0:17.500", failed);
    }

    [Fact]
    public async Task Detail_OffersSendToStravaOnlyWhileConnected()
    {
        var connected = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.Connected));
        Assert.Contains("Send to Strava", connected);
        Assert.Contains("data-testid=\"export-send\"", connected);
        Assert.DoesNotContain("export-send-again", connected);

        Assert.DoesNotContain("export-connect-to-send", connected);

        // Without a working connection the rider is offered to connect (and come back) instead.
        var notConnected = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.NotConnected));
        Assert.DoesNotContain("export-send", notConnected);
        Assert.Contains("data-testid=\"export-connect-to-send\"", notConnected);
        Assert.Contains("Connect Strava to send", notConnected);

        var reconnect = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.ReconnectNeeded));
        Assert.DoesNotContain("export-send", reconnect);
        Assert.Contains("Reconnect Strava to send", reconnect);
        var sentReconnect = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.ReconnectNeeded, job: ExportJobStatus.Done));
        Assert.DoesNotContain("export-send", sentReconnect);

        // A sent session offers only "Send again", for an activity deleted on Strava without a delete event.
        var sent = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.Connected, job: ExportJobStatus.Done));
        Assert.Contains("On Strava", sent);
        Assert.Contains("href=\"https://www.strava.com/activities/77\"", sent);
        Assert.DoesNotContain("data-testid=\"export-send\"", sent);
        Assert.Contains("data-testid=\"export-send-again\"", sent);
        Assert.Contains("Send again", sent);

        var deleted = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.Connected, job: ExportJobStatus.Deleted));
        Assert.Contains("data-testid=\"export-send\"", deleted);
        Assert.DoesNotContain("export-send-again", deleted);

        // Auto-export: the session says it went automatically, and that a recompute left Strava behind.
        var automatic = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.Connected,
            job: ExportJobStatus.Done, automatic: true));
        Assert.Contains("Sent automatically", automatic);
        Assert.Contains("Out of date on Strava", automatic);
        Assert.Contains("Delete the activity on Strava and send the session again", automatic);
        Assert.DoesNotContain("Sent automatically", sent);
        Assert.DoesNotContain("Out of date on Strava", sent);
    }

    [Fact]
    public async Task Detail_HidesStravaWhenItIsNotSetUp()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false));
        Assert.DoesNotContain("Send to Strava", html);
        Assert.DoesNotContain("export-connect-to-send", html);
        Assert.DoesNotContain("On Strava", html);
    }

    [Fact]
    public async Task Detail_ReadsNoSamplesUntilASetOrResultIsOpened()
    {
        var calls = new List<string>();
        await Render(samplesFail: false, breakAfter: 30, calls: calls);
        Assert.Contains(nameof(IRiderSessionService.GetSetsAsync), calls);
        Assert.DoesNotContain(nameof(IRiderSessionService.GetSamplesAsync), calls);
    }

    [Fact]
    public async Task Detail_SprintBreakdownRowsOpenWithoutASet()
    {
        // Without sets there is no drill-down; a result with a sprint breakdown still opens it from its row.
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: true, breakdown: true));

        Assert.Contains("data-testid=\"sprint-breakdown-toggle\"", html);
        Assert.Contains("vt-clickable-row", html);
        Assert.DoesNotContain("data-testid=\"passings-toggle\"", html);
    }

    [Fact]
    public async Task Detail_RowsWithoutBreakdownOrSetAreNotClickable()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: true));

        Assert.DoesNotContain("vt-clickable-row", html);
    }

    [Fact]
    public async Task Detail_ShowsDeviceDataWithChartsAndDistanceOverTheMeasuringLine()
    {
        var devices = new FakeDeviceRecordingService();
        devices.Sessions[SessionId] = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices));

        Assert.Contains("data-testid=\"device-data\"", html);
        Assert.Contains("Recorded with Garmin Fenix 8", html);
        Assert.Contains("data-testid=\"session-power-bests\"", html);
        Assert.Contains("Peak (1 s)", html);
        Assert.Contains(">1,104 W<", html);
        Assert.Contains("7.39 m · 92.6″", html);
        Assert.Contains("data-chart=\"device-speed\"", html);
        Assert.Contains("From the device's speed sensor, pinned to every passing", html);
        Assert.Contains("data-chart=\"device-heart-rate\"", html);
        Assert.Contains("data-chart=\"device-power\"", html);
        Assert.Contains("Show cadence", html);
        Assert.DoesNotContain("data-chart=\"device-cadence\"", html); // behind the switch
        Assert.Contains("data-testid=\"device-upload\"", html);
        Assert.Contains("data-testid=\"device-delete\"", html);
        Assert.Contains("Distance over the measuring line", html);
        Assert.Contains("+1.3 %", html);
        // The speed and device cards collapse from their titles and start open.
        Assert.Matches("aria-expanded=\"true\"[^>]*>(?:(?!</button>).)*<span>Speed over the session</span>", html.ReplaceLineEndings(""));
        Assert.Matches("aria-expanded=\"true\"[^>]*>(?:(?!</button>).)*<span>Device data</span>", html.ReplaceLineEndings(""));
        Assert.DoesNotContain("No device data yet", html);
        Assert.Equal([(null, SessionId)], devices.Calls);
    }

    [Fact]
    public async Task Detail_ShowsAveragePowerInTheResultsOnlyWhenTheDeviceRecordedIt()
    {
        var devices = new FakeDeviceRecordingService();
        var recording = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        devices.Sessions[SessionId] = recording with { Samples = recording.Samples.Select(s => s with { Power = 321 }).ToList() };
        var with = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices));
        devices.Sessions[SessionId] = recording with { Samples = recording.Samples.Select(s => s with { Power = null }).ToList() };
        var heartRateOnly = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices));
        var none = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false));

        Assert.Contains("data-column=\"power\">Avg. power (W)</th>", with);
        Assert.Equal(2, with.Split(">321 W</td>").Length - 1); // both laps of the chosen item
        Assert.Contains("data-chart=\"device-heart-rate\"", heartRateOnly);
        Assert.DoesNotContain("data-column=\"power\"", heartRateOnly);
        Assert.DoesNotContain("data-column=\"power\"", none);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Detail_ShowsAveragePowerPerPartOnlyWhenTheDeviceRecordedIt(bool recorded)
    {
        var devices = new FakeDeviceRecordingService();
        var recording = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        // The result ends at 4:18; its first part at 4:09 has no power, so that part shows a dash.
        devices.Sessions[SessionId] = recording with
        {
            Samples = recording.Samples.Select(s => s with { Power = recorded && s.Time > Start.AddSeconds(249) ? 321 : null }).ToList()
        };
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices, clicks: ["result-row", "part-row"]));

        var parts = html[html.IndexOf("data-table=\"parts\"", StringComparison.Ordinal)..];
        parts = parts[..parts.IndexOf("</div>", StringComparison.Ordinal)];
        var heading = parts[..parts.IndexOf("</thead>", StringComparison.Ordinal)];
        Assert.Equal(recorded, heading.Contains("data-column=\"power\">Avg. power (W)</th>"));
        Assert.Equal(recorded, html.Contains(">321 W</td>"));
        // The row under an opened part spans every column.
        Assert.Contains($"<td colspan=\"{heading.Split("<th ").Length - 1}\" class=\"vt-part-passings\">", parts);
    }

    [Fact]
    public async Task Detail_ExplainsTheUploadWhenTheRiderHasNoDeviceData()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false));

        Assert.Contains("data-testid=\"device-data\"", html);
        Assert.Contains("No device data yet", html);
        Assert.Contains("Export original; you can upload the downloaded ZIP file", html);
        Assert.Contains("data-testid=\"device-upload\"", html);
        Assert.Contains("accept=\".fit,.zip,", html);
        Assert.Contains("application/zip", html);
        Assert.DoesNotContain("Distance over the measuring line", html);
    }

    [Fact]
    public async Task Detail_FallsBackToTimingSpeedAndHidesAMissingDistanceFigure()
    {
        var devices = new FakeDeviceRecordingService();
        devices.Sessions[SessionId] = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20), speed: false, extra: null, device: null);
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices));

        Assert.Contains("Device recording", html); // no device name in the file
        Assert.Contains("data-chart=\"device-speed\"", html);
        Assert.Contains("Between timing points", html);
        Assert.Contains("data-chart=\"device-heart-rate\"", html);
        Assert.DoesNotContain("Distance over the measuring line", html);
    }

    [Fact]
    public async Task Detail_CoachSeesDeviceDataReadOnly()
    {
        var rider = Guid.Parse("5e55e55e-0000-4000-8000-0000000000c0");
        var devices = new FakeDeviceRecordingService();
        devices.Sessions[SessionId] = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices, rider: rider));

        Assert.Contains("data-chart=\"device-heart-rate\"", html);
        Assert.Contains("from the rider's head unit or watch", html);
        Assert.Contains("+1.3 %", html);
        Assert.DoesNotContain("data-testid=\"device-upload\"", html);
        Assert.DoesNotContain("data-testid=\"device-delete\"", html);
        Assert.Equal([(rider, SessionId)], devices.Calls);
    }

    private static readonly SessionSteadyEffortsDTO Steady = new(
        [
            new(Start.AddMinutes(2), Start.AddMinutes(4), 7, 1750, 12.4, 268.4, false, 1, 1.193, true, 0.221, 0.214, 0.229),
            new(Start.AddMinutes(8), Start.AddMinutes(10), 6, 1500, 12.5, 171, true, 4, 1.193, false, 0.128, 0.122, 0.135),
        ], null, null, 86, 0.0025, 0.98);

    [Fact]
    public async Task Detail_ShowsSteadyEffortsWithWhatWentIntoThemAndTheWeightOnlyToTheRider()
    {
        var devices = new FakeDeviceRecordingService { SteadyEfforts = Steady };
        devices.Sessions[SessionId] = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        var own = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices));

        Assert.Contains("CdA 0.221 m²", own);
        Assert.Contains("Laps 0.214–0.229 m²", own);
        Assert.Contains("Air 1.193 kg/m³ (estimated)", own);
        Assert.Contains("Other riders on track: 4", own);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(own, "Somebody was timed just ahead"));
        Assert.Contains("rolling resistance of 0.0025", own);
        Assert.Contains("data-testid=\"steady-weight\"", own);
        Assert.Contains("value=\"86\"", own);

        devices.SteadyEfforts = Steady with { TotalMass = null };
        var coach = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices, rider: Guid.NewGuid()));
        Assert.Contains("CdA 0.221 m²", coach);
        Assert.DoesNotContain("data-testid=\"steady-weight\"", coach);
        Assert.Contains("rounded to the nearest 10 kg here", coach);
        Assert.DoesNotContain("rounded to the nearest 10 kg", own);

        Assert.DoesNotContain("The air density is not known for this stretch", own);
        devices.SteadyEfforts = Steady with { Efforts = [Steady.Efforts[0], Steady.Efforts[1] with { AirDensity = null, DragArea = null, DragAreaLapMin = null, DragAreaLapMax = null }] };
        Assert.Contains("The air density is not known for this stretch", System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices)));
    }

    [Fact]
    public async Task Detail_SaysWhyThereIsNoDragAreaAndShowsNothingWithoutPower()
    {
        var devices = new FakeDeviceRecordingService
        {
            SteadyEfforts = Steady with
            {
                Efforts = Steady.Efforts.Select(e => e with { DragArea = null, DragAreaLapMin = null, DragAreaLapMax = null }).ToList(),
                DragAreaMissing = DragAreaMissingReasons.TotalMass, TotalMass = null
            }
        };
        devices.Sessions[SessionId] = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        async Task<string> Html(Guid? rider = null) => System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices, rider: rider));

        var unset = await Html();
        Assert.Contains("Enter your weight to see CdA.", unset);
        Assert.Contains("data-testid=\"steady-weight\"", unset);
        Assert.DoesNotContain("m²", unset);
        Assert.Contains("The rider has not entered their weight", await Html(Guid.NewGuid()));

        devices.SteadyEfforts = devices.SteadyEfforts with { DragAreaMissing = DragAreaMissingReasons.Outdoor };
        var outdoor = await Html();
        Assert.Contains("No CdA outdoors", outdoor);
        Assert.DoesNotContain("data-testid=\"steady-weight\"", outdoor);

        foreach (var reason in new[] { NoSteadyEffortReasons.NoLaps, NoSteadyEffortReasons.Uneven, NoSteadyEffortReasons.Traffic, NoSteadyEffortReasons.HighLine, NoSteadyEffortReasons.Derny })
        {
            devices.SteadyEfforts = Steady with { Efforts = [], NoneReason = reason };
            var none = await Html();
            Assert.Contains("data-testid=\"steady-none\"", none);
            Assert.DoesNotContain($"SteadyNone_{reason}", none);
        }

        devices.SteadyFailure = new HttpRequestException("down");
        Assert.Contains("The steady efforts could not be loaded.", await Html());
        devices.SteadyFailure = new HttpRequestException("older release", null, System.Net.HttpStatusCode.NotFound);
        Assert.DoesNotContain("data-testid=\"steady-efforts\"", await Html());
        devices.SteadyFailure = null;
        devices.SteadyEfforts = Steady;
        devices.Sessions[SessionId] = devices.Sessions[SessionId] with { Samples = devices.Sessions[SessionId].Samples.Select(s => s with { Power = null }).ToList() };
        Assert.DoesNotContain("data-testid=\"steady-efforts\"", await Html());
    }

    [Fact]
    public async Task Detail_HidesDeviceDataFromACoachWhenThereIsNone()
    {
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, rider: Guid.NewGuid()));

        Assert.DoesNotContain("data-testid=\"device-data\"", html);
        Assert.Contains("data-chart=\"speed\"", html);
    }

    [Fact]
    public async Task Detail_SaysExportsIncludeTheDeviceDataAndOffersToSendAgainWhenItCameLater()
    {
        var devices = new FakeDeviceRecordingService();
        devices.Sessions[SessionId] = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        // A device file uploaded after the send flags the export out of date (api/export-contract.md "Device data").
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, strava: ExportConnectionStatus.Connected, job: ExportJobStatus.Done,
            devices: devices, outOfDate: true));

        Assert.Contains("data-testid=\"export-device-note\"", html);
        Assert.Contains("Files and Strava uploads include heart rate, power and cadence from your device.", html);
        Assert.Contains("Out of date on Strava", html);
        Assert.Contains("data-testid=\"export-send-again\"", html);
    }

    [Fact]
    public async Task Detail_LeavesTheDeviceNoteOutWithoutDeviceDataAndForCoaches()
    {
        Assert.DoesNotContain("export-device-note", await Render(samplesFail: false, strava: ExportConnectionStatus.Connected));
        var devices = new FakeDeviceRecordingService();
        devices.Sessions[SessionId] = FakeDeviceRecordingService.Sample(Start, Start.AddMinutes(20));
        Assert.DoesNotContain("export-device-note", await Render(samplesFail: false, devices: devices, rider: Guid.NewGuid()));
    }

    [Fact]
    public async Task Detail_KeepsThePageWhenDeviceDataFails()
    {
        var devices = new FakeDeviceRecordingService { ReadFailure = new HttpRequestException("down") };
        var html = System.Net.WebUtility.HtmlDecode(await Render(samplesFail: false, devices: devices));

        Assert.Contains("The device data could not be loaded.", html);
        Assert.Contains("data-chart=\"speed\"", html);
        Assert.Contains("0:17.500", html);
    }

    private static string Record(List<string>? calls, string method)
    {
        calls?.Add(method);
        return method;
    }

    private static async Task<string> Render(bool samplesFail, bool list = false, int? breakAfter = null, ExportConnectionStatus? strava = null, ExportJobStatus? job = null, bool automatic = false,
        bool dropOff = false, List<string>? calls = null, bool breakdown = false, FakeDeviceRecordingService? devices = null, Guid? rider = null, bool? outOfDate = null,
        Func<IReadOnlyList<SessionLapPointView>>? lapPoints = null, string[]? clicks = null,
        Dictionary<Guid, IReadOnlyList<Guid>>? savedLaps = null, IReadOnlyList<SessionLeaderboardExclusionDTO>? exclusions = null)
    {
        var detail = new RiderSessionDetailDTO(
            new(SessionId, FacilityId, Start, Start.AddMinutes(30), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(25), 10000, 6.6, 15,
                3, [new(Lap, "Lap"), new(Kilometre, "1 km")]),
            [
                new(Lap, "Lap", 250, Guid.NewGuid(), TimeSpan.FromSeconds(17.5), 250 / 17.5, Start.AddMinutes(5), 2, 3,
                    true, Guid.NewGuid(), Start.AddDays(-7), TimeSpan.FromSeconds(18.1)),
                new(Kilometre, "1 km", 1000, Guid.NewGuid(), TimeSpan.FromSeconds(75), 1000 / 75.0, Start.AddMinutes(10), 1, 1,
                    false, null, null, null, BestLeaderboardExclusion: exclusions?[0].Kind)
            ]) { LeaderboardExclusions = exclusions ?? [] };
        IReadOnlyList<RiderSessionEntryDTO> entries =
        [
            new(Guid.NewGuid(), Lap, Start.AddMinutes(4), Start.AddMinutes(4).AddSeconds(18), TimeSpan.FromSeconds(18), 250 / 18.0, 250, true, null),
            new(detail.Bests[0].BestEntryId!.Value, Lap, Start.AddMinutes(5).AddSeconds(-17.5), Start.AddMinutes(5), TimeSpan.FromSeconds(17.5), 250 / 17.5, 250, true, null),
            new(Guid.NewGuid(), Kilometre, Start.AddMinutes(9), Start.AddMinutes(10), TimeSpan.FromSeconds(75), 1000 / 75.0, 1000, true, null)
        ];
        if (breakdown)
        {
            var sprint = new StatisticsSprintBreakdownDTO(null, null, [], null, null, 0.05, TimeSpan.FromSeconds(0.4));
            entries = entries.Select(e => e.StatisticsItemId == Lap ? e with { Breakdown = sprint } : e).ToList();
        }
        if (clicks is not null) entries = entries.Select(e => e with { PartCount = 2 }).ToList();
        IReadOnlyList<RiderSessionEntryDTO> parts = Enumerable.Range(0, 2).Select(i => new RiderSessionEntryDTO(Guid.NewGuid(), Lap,
            Start.AddSeconds(240 + 9 * i), Start.AddSeconds(249 + 9 * i), TimeSpan.FromSeconds(9), 125 / 9.0, 125, true, null)).ToList();
        var samples = new RiderSessionSamplesDTO(Enumerable.Range(1, 60)
            .Select(i => new RiderSessionSampleDTO(Start.AddSeconds(20 * (i - 1)), Start.AddSeconds(20 * i),
                TimeSpan.FromSeconds(i == breakAfter ? 300 : 20), 250, 12.5))
            .ToList(), Truncated: true);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLocalization(options => options.ResourcesPath = "Resources");
        services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
        services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton<VeloTime.WebUI.Mud.Client.Conditions.IRiderConditionsService>(new FakeRiderConditionsService());
        services.AddSingleton<IDeviceRecordingService>(devices ?? new FakeDeviceRecordingService());
        var sets = TestSessionSets.From(samples.Samples, [new(500, TimeSpan.FromSeconds(40), 12.5), new(1000, TimeSpan.FromSeconds(80), 12.5)]) with { Truncated = true };
        services.AddSingleton<IRidingTeamsService>(new FakeRidingTeams(empty: true)).AddSingleton<ITeamEffortsService>(new FakeTeamEfforts(empty: true));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IRiderSessionService>((method, arguments) => Record(calls, method.Name) switch
        {
            nameof(IRiderSessionService.GetAsync) => detail,
            nameof(IRiderSessionService.GetRiderProfileAsync) => new RiderProfileDTO(rider ?? Guid.Empty, "Coached Rider", false),
            nameof(IRiderSessionService.GetSelectedItemsAsync) => list ? (IReadOnlyList<Guid>)[Kilometre] : (IReadOnlyList<Guid>)[],
            nameof(IRiderSessionService.ListAsync) => new RiderSessionsPageDTO([detail.Session], null),
            nameof(IRiderSessionService.GetTrendAsync) => new RiderItemTrendDTO(Kilometre,
            [
                new(Guid.NewGuid(), Start.AddDays(-7), TimeSpan.FromSeconds(78), 1000 / 78.0),
                new(SessionId, Start, TimeSpan.FromSeconds(75), 1000 / 75.0)
            ]),
            nameof(IRiderSessionService.GetDropOffTrendAsync) => new RiderDropOffTrendDTO(Kilometre, dropOff
                ?
                [
                    new(Guid.NewGuid(), Start.AddDays(-7), 3, 0.05, 0.04, TimeSpan.FromSeconds(12), 16),
                    new(SessionId, Start, 4, 0.03, 0.02, TimeSpan.FromSeconds(11.8), 16.4)
                ]
                : []),
            nameof(IRiderSessionService.GetEntriesAsync) => entries,
            nameof(IRiderSessionService.GetPartsAsync) => parts,
            nameof(IRiderSessionService.GetSetsAsync) => samplesFail ? throw new HttpRequestException("down") : sets,
            nameof(IRiderSessionService.GetSamplesAsync) => arguments!.Length == 5
                ? TestSessionSets.Inside(samples.Samples, (DateTimeOffset)arguments[2]!, (DateTimeOffset)arguments[3]!)
                : samples,
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IExportService>((method, arguments) => method.Name switch
        {
            nameof(IExportService.GetLapPointsAsync) => savedLaps is null ? throw new HttpRequestException("down")
                : (IReadOnlyList<ExportLapPointsDTO>)savedLaps.Select(choice => new ExportLapPointsDTO(choice.Key, choice.Value)).ToList(),
            nameof(IExportService.SaveLapPointsAsync) => new ExportLapPointsDTO((Guid)arguments[0]!, savedLaps![(Guid)arguments[0]!] = (IReadOnlyList<Guid>)arguments[1]!),
            nameof(IExportService.GetConnectionsAsync) => strava is { } status
                ? (IReadOnlyList<ExportConnectionDTO>)[new(ExportProviders.Strava, status, Start, "42")]
                : (IReadOnlyList<ExportConnectionDTO>)[],
            nameof(IExportService.GetSessionExportsAsync) => job is { } done
                ? (IReadOnlyList<ExportJobDTO>)[new(Guid.NewGuid(), SessionId, ExportProviders.Strava, done, "https://www.strava.com/activities/77", null, Start, Start, automatic, outOfDate ?? automatic)]
                : (IReadOnlyList<ExportJobDTO>)[],
            _ => throw new NotSupportedException(method.Name)
        }));
        services.AddSingleton(PlatformServiceTests.TestProxy.Create<IFacilityService>((method, _) => method.Name switch
        {
            nameof(IFacilityService.GetFacilitiesAsync) or nameof(IFacilityService.GetVisibleFacilitiesAsync) => (IEnumerable<FacilityView>)[new FacilityView { Id = FacilityId, Name = "Arena" }],
            nameof(IFacilityService.GetLapPointsAsync) => lapPoints?.Invoke() ?? [],
            _ => throw new NotSupportedException(method.Name)
        }));
        await using var provider = services.BuildServiceProvider();
        var page = DisplayTestRendering.Parameters<DetailPage>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(DetailPage.Id)] = SessionId, [nameof(DetailPage.RiderId)] = rider }));
        if (clicks is not null)
        {
            await using var clickable = new ClickableHtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            return await clickable.RenderAsync<CascadingValue<EffectiveDisplaySettings>>(page, clicks);
        }
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<EffectiveDisplaySettings>>(list
                ? DisplayTestRendering.Parameters<ListPage>()
                : page)).ToHtmlString());
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", $"http://localhost/sessions/{SessionId}");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSDisconnectedException("Static rendering");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new JSDisconnectedException("Static rendering");
    }
}
