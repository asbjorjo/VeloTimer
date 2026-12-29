using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Facilities.Interface.Course;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Challenges.Interface;
using ChallengesClient = VeloTime.Module.Challenges.Client;
using FacilitiesClient = VeloTime.Module.Facilities.Client;
using NotificationsClient = VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using StatisticsClient = VeloTime.Module.Statistics.Client;

namespace VeloTime.Module.Displays.Content;

/// <summary>Cache keys and lifetimes of composed display content (all in the shared HybridCache).</summary>
public static class DisplayContentCache
{
    /// <summary>Upper bound of a composed panel's lifetime; the display's RefreshSeconds lowers it.</summary>
    public static readonly TimeSpan MaximumPanelLifetime = TimeSpan.FromSeconds(10);
    /// <summary>Lifetime of an unavailable panel or failed lookup, so a dependency outage is retried soon.</summary>
    public static readonly TimeSpan FailureLifetime = TimeSpan.FromSeconds(3);
    /// <summary>Facility names and facility item lists change rarely.</summary>
    public static readonly TimeSpan ReferenceLifetime = TimeSpan.FromSeconds(60);
    /// <summary>Bound on each Statistics or Facilities call, below the screens' shortest refresh.</summary>
    public static readonly TimeSpan DependencyTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a panel's last good data stays available to stand in for a failed or timed-out read. Screens are
    /// public: stale data is better than an unavailable panel. The key carries the period bounds, so a new day or
    /// season never shows the previous one's data.
    /// </summary>
    public static readonly TimeSpan LastGoodLifetime = TimeSpan.FromHours(12);

    public static string LastGood(string panelKey) => panelKey + ":last-good";

    public static TimeSpan PanelLifetime(int refreshSeconds) =>
        TimeSpan.FromSeconds(Math.Clamp(refreshSeconds, 1, (int)MaximumPanelLifetime.TotalSeconds));

    public static string Panel(Guid displayId, long version, Guid panelId, DisplayResolvedPeriodDTO? period) =>
        $"velotime:displays:panel:v1:{displayId:D}:{version.ToString(CultureInfo.InvariantCulture)}:{panelId:D}:{Bounds(period)}";

    /// <summary>Drafts have no stable id or version: the key is a hash of everything the panel's data depends on.</summary>
    public static string PreviewPanel(Guid facilityId, DisplayPanelKind kind, DisplayPanelSettingsDTO settings, DisplayResolvedPeriodDTO? period)
    {
        var identity = $"{facilityId:D}|{DisplayEnumConverter<DisplayPanelKind>.Code(kind)}|{JsonSerializer.Serialize(settings, Json)}|{Bounds(period)}";
        return $"velotime:displays:preview-panel:v1:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))}";
    }

    public static string FacilityName(Guid facilityId) => $"velotime:displays:facility-name:v1:{facilityId:D}";
    /// <summary>The facility's current sport name (docs/multi-sport-plan.md), for the screen's participant words.</summary>
    public static string FacilitySport(Guid facilityId) => $"velotime:displays:facility-sport:v1:{facilityId:D}";
    public static string FacilityItems(Guid facilityId) => $"velotime:displays:facility-items:v1:{facilityId:D}";
    /// <summary>The facility's notices for everyone (Notifications), shared by every screen at the facility.</summary>
    public static string FacilityNotices(Guid facilityId) => $"velotime:displays:facility-notices:v1:{facilityId:D}";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string Bounds(DisplayResolvedPeriodDTO? period) => period is null
        ? "-"
        : $"{Instant(period.FromUtc)}:{Instant(period.ToUtc)}";

    private static string Instant(DateTimeOffset? value) =>
        value is { } v ? v.UtcTicks.ToString(CultureInfo.InvariantCulture) : "-";

    internal static HybridCacheEntryOptions Lifetime(TimeSpan lifetime) => new() { Expiration = lifetime, LocalCacheExpiration = lifetime };
}

/// <summary>
/// Composes a display's live content from Statistics (latest, leaderboard, lap totals, activity, item discovery),
/// Facilities (name), Conditions, Challenges and Notifications (the facility's notices). Each panel is cached on its own and fails on its own:
/// a dependency failure makes that panel <c>unavailable</c> and never fails the snapshot.
/// </summary>
public sealed class DisplayContentComposer(
    StatisticsClient.IStatisticsClient statistics,
    FacilitiesClient.IFacilitiesClient facilities,
    NotificationsClient.INotificationsClient notifications,
    VeloTime.Module.Conditions.Client.IConditionsClient conditions,
    ChallengesClient.IChallengesClient challenges,
    HybridCache cache,
    TimeProvider clock,
    ILogger<DisplayContentComposer> logger)
{
    /// <summary>Composes a saved display; panel data is cached by display id, version, panel id and period bounds.</summary>
    public Task<DisplayContentDTO> ComposeAsync(PublicDisplayDTO display, CancellationToken ct = default) =>
        ComposeAsync(display, preview: false, ct);

    /// <summary>
    /// Composes a normalised, unsaved draft. Id is <see cref="Guid.Empty"/>, Version 0, and pages and panels without
    /// an id get placeholder ids; panel data is cached by a hash of the panel's data inputs.
    /// </summary>
    public Task<DisplayContentDTO> ComposePreviewAsync(DisplayDraftDTO draft, CancellationToken ct = default) =>
        ComposeAsync(new PublicDisplayDTO(Guid.Empty, 0, draft.FacilityId, draft.Slug, draft.Name, draft.Theme, draft.Language,
            draft.TimeZone, draft.SeasonStartMonth, draft.SeasonEndMonth, draft.RefreshSeconds, draft.Header, draft.Footer,
            draft.Pages, clock.GetUtcNow()), preview: true, ct);

    /// <summary>Deterministic placeholder for a draft page (slot -1) or panel without an id.</summary>
    public static Guid PlaceholderId(int pageIndex, int slot) =>
        Guid.Parse($"00000000-0000-0000-{pageIndex + 1:x4}-{slot + 1:x12}");

    private async Task<DisplayContentDTO> ComposeAsync(PublicDisplayDTO display, bool preview, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(display.TimeZone);
        var lifetime = DisplayContentCache.PanelLifetime(display.RefreshSeconds);
        var items = new Lazy<Task<Dictionary<Guid, string>?>>(() => FacilityItemsAsync(display.FacilityId, ct));
        // Name and sport are cached apart but read from one Facilities call when both miss.
        var facility = new SharedFetch<FacilitiesClient.FacilityDTO>(token => facilities.GetFacilityAsync(display.FacilityId, token));
        var facilityName = FacilityNameAsync(display.FacilityId, facility, ct);
        var facilitySport = FacilitySportAsync(display.FacilityId, facility, ct);
        var notices = display.Footer.ShowNotices ? NoticesAsync(display, lifetime, now, ct) : Task.FromResult<IReadOnlyList<DisplayNoticeDTO>>([]);

        var pages = display.Pages.Select((page, index) => (page, index)).ToArray();
        var panelTasks = pages.Select(p => Task.WhenAll(p.page.Panels.Select(panel =>
        {
            var id = panel.Id ?? PlaceholderId(p.index, panel.Slot);
            var period = panel.Settings.Period is { } configured
                ? DisplayPeriodResolver.Resolve(configured, zone, display.SeasonStartMonth, display.SeasonEndMonth, now)
                : null;
            return PanelAsync(display, preview, id, panel, period, lifetime, items, now, ct);
        }))).ToArray();
        await Task.WhenAll(panelTasks.Cast<Task>().Append(facilityName).Append(facilitySport).Append(notices));

        var composedPages = pages.Select(p => new DisplayContentPageDTO(
            p.page.Id ?? PlaceholderId(p.index, -1), p.index, p.page.Title, p.page.DurationSeconds, p.page.Layout,
            panelTasks[p.index].Result.OrderBy(x => x.Slot).ToArray())).ToArray();
        return new DisplayContentDTO(display.Id, display.Version, display.Slug, display.Name, display.Theme, display.Language,
            display.RefreshSeconds, display.TimeZone, new DisplayContentFacilityDTO(display.FacilityId, await facilityName, await facilitySport),
            display.Header, display.Footer with { SponsorAssetIds = display.Footer.SponsorAssetIds ?? [] }, composedPages, now, preview,
            Notices: await notices);
    }

    /// <summary>A facility notice as cached: both languages and its times, so each request filters by its own now.</summary>
    internal sealed record CachedNotice(Guid Id, NotificationSeverity Severity, string EnglishTitle, string EnglishBody,
        string NorwegianTitle, string NorwegianBody, DateTimeOffset StartsAtUtc, DateTimeOffset? EndsAtUtc);

    internal sealed record NoticeData(IReadOnlyList<CachedNotice> Items, bool Failed = false);

    /// <summary>
    /// The facility's notices for everyone that are active at <paramref name="now"/>, in the display's language, most
    /// severe first. Read anonymously, so audience-restricted notices never reach a public screen. A failed read serves
    /// the last good list; with none, the screen shows no notices.
    /// </summary>
    private async Task<IReadOnlyList<DisplayNoticeDTO>> NoticesAsync(PublicDisplayDTO display, TimeSpan lifetime, DateTimeOffset now,
        CancellationToken ct)
    {
        var data = await CachedWithLastGoodAsync(DisplayContentCache.FacilityNotices(display.FacilityId), lifetime, async token =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(DisplayContentCache.DependencyTimeout);
            try
            {
                var list = await notifications.GetActiveNotificationsAsync([display.FacilityId], timeout.Token);
                return new NoticeData(list.Items.Where(n => n.FacilityId == display.FacilityId).Select(n => new CachedNotice(n.Id, n.Severity,
                    n.Content.English.Title, n.Content.English.Body, n.Content.NorwegianBokmal.Title, n.Content.NorwegianBokmal.Body,
                    n.StartsAtUtc, n.EndsAtUtc)).ToArray());
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(e, "Notifications read for display facility {FacilityId} failed.", display.FacilityId);
                return new NoticeData([], Failed: true);
            }
        }, data => data.Failed, ct);
        var norwegian = display.Language == DisplayLanguage.NorwegianBokmal;
        return data.Items
            .Where(n => n.StartsAtUtc <= now && (n.EndsAtUtc is not { } end || end > now))
            .OrderByDescending(n => n.Severity).ThenByDescending(n => n.StartsAtUtc).ThenBy(n => n.Id)
            .Select(n => new DisplayNoticeDTO(n.Id, (DisplayNoticeSeverity)(int)n.Severity,
                norwegian ? n.NorwegianTitle : n.EnglishTitle, norwegian ? n.NorwegianBody : n.EnglishBody))
            .ToArray();
    }

    private async Task<DisplayContentPanelDTO> PanelAsync(PublicDisplayDTO display, bool preview, Guid id, DisplayPanelDTO panel,
        DisplayResolvedPeriodDTO? period, TimeSpan lifetime, Lazy<Task<Dictionary<Guid, string>?>> items, DateTimeOffset now,
        CancellationToken ct)
    {
        var settings = panel.Settings;
        var result = new DisplayContentPanelDTO(id, panel.Slot, panel.Kind, panel.Title, settings, DisplayPanelStatus.Ok, Period: period);
        switch (panel.Kind)
        {
            case DisplayPanelKind.Text:
                return result with { Text = new DisplayTextDTO(settings.Text ?? "") };
            case DisplayPanelKind.Image when settings.AssetId is { } asset:
                return result with { Image = new DisplayImageDTO(asset, settings.Fit ?? DisplayImageFit.Fit) };
            case DisplayPanelKind.Image:
                return result with { Status = DisplayPanelStatus.NotConfigured };
        }

        var key = preview
            ? DisplayContentCache.PreviewPanel(display.FacilityId, panel.Kind, settings, period)
            : DisplayContentCache.Panel(display.Id, display.Version, id, period);
        var data = await CachedAsync(key, lifetime,
            token => LoadPanelAsync(display.FacilityId, display.TimeZone, panel.Kind, settings, period, items, token), ct);

        result = result with { Status = data.Status, Reason = data.Reason, ItemName = data.ItemName, LapTotals = data.LapTotals };
        if (data.Status != DisplayPanelStatus.Ok) return result;
        return panel.Kind switch
        {
            DisplayPanelKind.LatestResults => result with
            {
                LatestResults = new DisplayLatestResultsDTO((data.Latest ?? []).Select(row => row with
                {
                    IsNew = settings.HighlightSeconds is int seconds && seconds > 0 && row.TimeEndUtc > now - TimeSpan.FromSeconds(seconds),
                    IsBestOfDay = row.IsBestOfDay && settings.HideBestOfDay != true
                }).ToArray())
            },
            DisplayPanelKind.Leaderboard => result with { Leaderboard = data.Leaderboard },
            DisplayPanelKind.Activity => result with { Activity = data.Activity },
            DisplayPanelKind.Conditions => result with { Conditions = data.Conditions },
            DisplayPanelKind.TrackMap => result with { TrackMap = data.TrackMap },
            DisplayPanelKind.Challenge => result with { Challenge = data.Challenge },
            _ => result
        };
    }

    /// <summary>The cached part of a panel: Statistics data before request-time flags (IsNew).</summary>
    internal sealed record PanelData(
        DisplayPanelStatus Status,
        DisplayPanelStatusReason? Reason = null,
        string? ItemName = null,
        IReadOnlyList<DisplayLatestResultRowDTO>? Latest = null,
        DisplayLeaderboardDTO? Leaderboard = null,
        DisplayLapTotalsDTO? LapTotals = null,
        DisplayActivityDTO? Activity = null,
        DisplayConditionsDTO? Conditions = null,
        DisplayTrackMapDTO? TrackMap = null,
        DisplayChallengeDTO? Challenge = null)
    {
        public bool Failed => Status == DisplayPanelStatus.Unavailable;
    }

    /// <summary>
    /// Loads a panel from Statistics. The display's time zone decides "today" for the birthday and best-of-day flags
    /// (issue #406); the panel cache lives at most <see cref="DisplayContentCache.MaximumPanelLifetime"/>, so the flags
    /// follow local midnight without a date in the cache key.
    /// </summary>
    private async Task<PanelData> LoadPanelAsync(Guid facilityId, string timeZone, DisplayPanelKind kind, DisplayPanelSettingsDTO settings,
        DisplayResolvedPeriodDTO? period, Lazy<Task<Dictionary<Guid, string>?>> items, CancellationToken ct)
    {
        string? itemName = null;
        if (kind is DisplayPanelKind.LatestResults or DisplayPanelKind.Leaderboard)
        {
            if (settings.ItemId is not { } item) return new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ItemNotAtFacility);
            // Discovery failing is not fatal: the read below still runs, without the item's name.
            if (await items.Value is { } known)
            {
                if (!known.TryGetValue(item, out itemName))
                    return new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ItemNotAtFacility);
            }
        }

        return await CallAsync(kind, async token =>
        {
            var facility = facilityId.ToString("D");
            var limit = (settings.Rows ?? DisplayLimits.Rows(kind)?.Default ?? 10).ToString(CultureInfo.InvariantCulture);
            switch (kind)
            {
                case DisplayPanelKind.LatestResults:
                {
                    var response = await statistics.GetPublicFacilityLatestEntriesAsync(facility, settings.ItemId!.Value.ToString("D"), limit,
                        ThresholdBelow(settings.Threshold), ThresholdAbove(settings.Threshold), ExcludeDernyPaced(settings), timeZone,
                        Shows(settings, DisplayResultColumn.DayBest), Shows(settings, DisplayResultColumn.LapsToday), token);
                    return new PanelData(DisplayPanelStatus.Ok, ItemName: itemName, Latest: response.Entries.Select(e =>
                        new DisplayLatestResultRowDTO(e.Id, e.ProfileName, Duration(e.Duration), e.SpeedMetresPerSecond,
                            e.DistanceMetres, e.TimeEnd.ToUniversalTime(), e.SplitDurations.Select(Duration).ToArray(), false,
                            e.IsBirthday, e.IsBestOfDay, e.DernyPaced)
                        {
                            Intermediates = (e.Intermediates ?? []).Select(i => new DisplayIntermediateTimeDTO(i.DistanceMetres, Duration(i.Elapsed))).ToArray(),
                            RiderDayBest = e.RiderDayBest is { } best ? Duration(best) : null,
                            RiderLapCount = e.RiderLapCount
                        }).ToArray());
                }
                case DisplayPanelKind.Leaderboard:
                {
                    var response = await statistics.GetPublicFacilityLeaderboardAsync(facility, settings.ItemId!.Value.ToString("D"),
                        Bound(period?.FromUtc), Bound(period?.ToUtc), limit,
                        ThresholdBelow(settings.Threshold), ThresholdAbove(settings.Threshold), ExcludeDernyPaced(settings), timeZone, token);
                    return new PanelData(DisplayPanelStatus.Ok, ItemName: itemName, Leaderboard: new DisplayLeaderboardDTO(response.Rows.Select(r =>
                        new DisplayLeaderboardRowDTO(r.Rank, r.EntryId, r.ProfileName, Duration(r.Duration), r.SpeedMetresPerSecond,
                            r.TimeEnd.ToUniversalTime(), r.IsBirthday, r.DernyPaced)).ToArray()));
                }
                case DisplayPanelKind.LapTotals:
                {
                    var measure = settings.Measure ?? DisplayLapMeasure.Laps;
                    var response = await statistics.GetPublicFacilityLapTotalsAsync(facility, Bound(period?.FromUtc), Bound(period?.ToUtc),
                        limit, measure == DisplayLapMeasure.Distance ? "distance" : "laps", timeZone, token);
                    var totals = new DisplayLapTotalsDTO(response.IsAvailable, measure, response.Rows.Select(r =>
                        new DisplayLapTotalsRowDTO(r.Rank, r.ProfileName, r.LapCount, r.TotalDistanceMetres, r.IsBirthday)).ToArray());
                    return response.IsAvailable
                        ? new PanelData(DisplayPanelStatus.Ok, LapTotals: totals)
                        : new PanelData(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoDefaultLapItem, LapTotals: totals);
                }
                case DisplayPanelKind.Activity:
                    return await ActivityAsync(facilityId, period, token);
                case DisplayPanelKind.Conditions:
                    return await ConditionsAsync(facilityId, token);
                case DisplayPanelKind.TrackMap:
                    // An item that is no longer timed here only costs the riders' times: the map still shows.
                    if (settings.ItemId is { } timed && await items.Value is { } timedHere) itemName = timedHere.GetValueOrDefault(timed);
                    return await TrackMapAsync(facilityId, token) with { ItemName = itemName };
                case DisplayPanelKind.Challenge:
                    return await ChallengeAsync(facilityId, settings, token);
                default:
                    return new PanelData(DisplayPanelStatus.NotConfigured);
            }
        }, ct);
    }

    /// <summary>
    /// Statistics summarises at most 31 days, up to now. A period longer than that (plus an hour for a DST change in a
    /// calendar month), or all time, is notConfigured/periodTooLong. A period that has not started yet is all zeros.
    /// </summary>
    private async Task<PanelData> ActivityAsync(Guid facilityId, DisplayResolvedPeriodDTO? period, CancellationToken ct)
    {
        if (period?.FromUtc is not { } from || period.ToUtc is not { } to ||
            to - from > DisplayLimits.MaximumActivityPeriod + TimeSpan.FromHours(1))
            return new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.PeriodTooLong);
        // The generated client sends whole seconds without an offset ("s"): pass UTC and keep a second of margin.
        var now = clock.GetUtcNow();
        var end = to < now ? to : now;
        var start = from < end - DisplayLimits.MaximumActivityPeriod ? end - DisplayLimits.MaximumActivityPeriod : from;
        if (end - start < TimeSpan.FromSeconds(1))
            return new(DisplayPanelStatus.Ok, Activity: new DisplayActivityDTO(0, 0, 0, 0, TimeSpan.Zero));
        var response = await statistics.GetActivitySummaryAsync(start.ToUniversalTime(), end.ToUniversalTime(), facilityId, null, ct);
        return new(DisplayPanelStatus.Ok, Activity: new DisplayActivityDTO(response.ActiveNow, response.Sessions, response.Riders,
            response.DistanceMetres, Duration(response.ActiveWindow)));
    }

    /// <summary>
    /// The facility's conditions now. The Conditions API answers 404 when the facility shows none and 402 when it does not
    /// publish data: both are notConfigured/noConditions rather than a failure.
    /// </summary>
    private async Task<PanelData> ConditionsAsync(Guid facilityId, CancellationToken ct)
    {
        try
        {
            var now = await conditions.GetFacilityConditionsAsync(facilityId, ct);
            if (now is null) return new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoConditions);
            return new(DisplayPanelStatus.Ok, Conditions: new DisplayConditionsDTO(
                now.Environment == VeloTime.Module.Conditions.Interface.ConditionsEnvironment.Indoor, now.UpdatedAt, now.AirDensity,
                now.AirDensityEstimated, now.AirDensityMean, now.Pressure, now.PressureSeaLevel, now.Temperature, now.RelativeHumidity,
                now.OutsideTemperature, now.WindSpeed, now.WindFromDirection, now.Attribution?.Text, now.Attribution?.Url));
        }
        catch (VeloTime.Module.Conditions.Client.ApiException e) when (e.StatusCode is 402 or 404)
        {
            return new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoConditions);
        }
    }

    /// <summary>
    /// The challenge as it stands. Challenges answers 404 when it is gone, a draft, cancelled or does not count the
    /// facility: notConfigured/challengeNotAvailable rather than a failure.
    /// </summary>
    private async Task<PanelData> ChallengeAsync(Guid facilityId, DisplayPanelSettingsDTO settings, CancellationToken ct)
    {
        if (settings.ChallengeId is not { } id) return new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ChallengeNotAvailable);
        try
        {
            var challenge = await challenges.GetScreenChallengeAsync(facilityId, id, settings.Rows ?? DisplayLimits.Rows(DisplayPanelKind.Challenge)!.Value.Default,
                settings.ChallengeTeams == true ? true : null, ct);
            return new(DisplayPanelStatus.Ok, Challenge: new DisplayChallengeDTO(challenge.State switch
                {
                    ChallengeState.Upcoming => DisplayChallengeState.Upcoming,
                    ChallengeState.Running => DisplayChallengeState.Running,
                    ChallengeState.Settling => DisplayChallengeState.Settling,
                    _ => DisplayChallengeState.Final
                },
                challenge.EnglishName, challenge.NorwegianName, challenge.Metric switch
                {
                    ChallengeMetric.Laps => DisplayChallengeMetric.Laps,
                    ChallengeMetric.Distance => DisplayChallengeMetric.Distance,
                    ChallengeMetric.ActiveDays => DisplayChallengeMetric.ActiveDays,
                    _ => DisplayChallengeMetric.BestTime
                },
                challenge.ItemName, challenge.From, challenge.To, challenge.Goals.Select(g => new DisplayChallengeGoalDTO(g.Target, g.ReachedCount)).ToArray(),
                challenge.RiderCount, challenge.Rows.Select(r => new DisplayChallengeRowDTO(r.Rank, r.RiderName, r.Score, r.GoalLevel)).ToArray(), challenge.TeamCount));
        }
        catch (ChallengesClient.ApiException e) when (e.StatusCode == 404)
        {
            return new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ChallengeNotAvailable);
        }
    }

    /// <summary>The layouts the facility runs now, as far as they have an outline and a lap length to place riders on.</summary>
    private async Task<PanelData> TrackMapAsync(Guid facilityId, CancellationToken ct)
    {
        var layouts = await facilities.ListFacilityLayoutsAsync(facilityId, cancellationToken: ct);
        var tracks = layouts.Where(layout => layout.InUse).OrderBy(layout => layout.Id).Select(Track).OfType<DisplayTrackDTO>().ToArray();
        return tracks.Length == 0
            ? new(DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoTrackOutline)
            : new(DisplayPanelStatus.Ok, TrackMap: new DisplayTrackMapDTO(tracks));
    }

    private static DisplayTrackDTO? Track(FacilitiesClient.CourseLayoutDTO layout)
    {
        var outline = (layout.Outline ?? []).Select(point => point.ToArray()).ToArray();
        if (LayoutGeometry.Validate(outline) is not null) return null;
        var segments = layout.Segments.OrderBy(segment => segment.Order).ToArray();
        var course = segments.Select(segment => new CourseSegmentHistoryDTO
        {
            Order = segment.Order, StartPointId = segment.Start.Id, EndPointId = segment.End.Id, Length = segment.Length
        }).ToArray();
        var lap = LayoutGeometry.LapLength(course);
        if (lap <= 0) return null;
        var points = segments.SelectMany(segment => new[] { segment.Start, segment.End }).DistinctBy(point => point.Id).ToDictionary(point => point.Id);
        return new(layout.Id, LayoutGeometry.IsClosed(course), lap, outline, LayoutGeometry.PointOffsets(course)
            .OrderBy(offset => offset.Value)
            .Select(offset => new DisplayTrackPointDTO(offset.Key, points[offset.Key].Name ?? "", offset.Value, points[offset.Key].TimingPointId is not null))
            .ToArray());
    }

    private async Task<PanelData> CallAsync(DisplayPanelKind kind, Func<CancellationToken, Task<PanelData>> call, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DisplayContentCache.DependencyTimeout);
        try
        {
            return await call(timeout.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "The read for a {Kind} display panel failed.", kind);
            return new(DisplayPanelStatus.Unavailable, DisplayPanelStatusReason.DependencyFailed);
        }
    }

    /// <summary>One call shared by its callers: the first caller's token starts it.</summary>
    private sealed class SharedFetch<T>(Func<CancellationToken, Task<T>> fetch)
    {
        private readonly Lock gate = new();
        private Task<T>? task;

        public Task<T> GetAsync(CancellationToken token)
        {
            lock (gate) return task ??= fetch(token);
        }
    }

    private async Task<string?> FacilityNameAsync(Guid facilityId, SharedFetch<FacilitiesClient.FacilityDTO> facility, CancellationToken ct)
    {
        var name = await CachedReferenceAsync(DisplayContentCache.FacilityName(facilityId), async token =>
        {
            try
            {
                return new Reference<string>((await facility.GetAsync(token)).Name);
            }
            catch (FacilitiesClient.ApiException e) when (e.StatusCode == 404)
            {
                return new Reference<string>(null);
            }
        }, ct);
        return name;
    }

    /// <summary>The facility's current sport name; null when Facilities could not be reached or no longer knows it.</summary>
    private Task<string?> FacilitySportAsync(Guid facilityId, SharedFetch<FacilitiesClient.FacilityDTO> facility, CancellationToken ct) =>
        CachedReferenceAsync(DisplayContentCache.FacilitySport(facilityId), async token =>
        {
            try
            {
                return new Reference<string>((await facility.GetAsync(token)).CurrentSport.ToString());
            }
            catch (FacilitiesClient.ApiException e) when (e.StatusCode == 404)
            {
                return new Reference<string>(null);
            }
        }, ct);

    /// <summary>Statistics item id to name for the items with a public configuration at the facility; null when unknown.</summary>
    private Task<Dictionary<Guid, string>?> FacilityItemsAsync(Guid facilityId, CancellationToken ct) =>
        CachedReferenceAsync(DisplayContentCache.FacilityItems(facilityId), async token =>
        {
            var discovery = await statistics.GetPublicStatisticsDiscoveryAsync(token);
            var atFacility = discovery.Configurations.Where(c => c.FacilityId == facilityId).Select(c => c.StatisticsItemId).ToHashSet();
            return new Reference<Dictionary<Guid, string>>(discovery.Items.Where(i => atFacility.Contains(i.Id))
                .GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First().Name));
        }, ct);

    /// <summary>A reference lookup result; Failed entries live <see cref="DisplayContentCache.FailureLifetime"/>.</summary>
    internal sealed record Reference<T>(T? Value, bool Failed = false) where T : class;

    private async Task<T?> CachedReferenceAsync<T>(string key, Func<CancellationToken, Task<Reference<T>>> load, CancellationToken ct)
        where T : class
    {
        async Task<Reference<T>> Guarded(CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(DisplayContentCache.DependencyTimeout);
            try
            {
                return await load(timeout.Token);
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(e, "Display reference lookup {Key} failed.", key);
                return new Reference<T>(null, Failed: true);
            }
        }
        return (await CachedCoreAsync(key, DisplayContentCache.ReferenceLifetime, Guarded, r => r.Failed, ct)).Value;
    }

    /// <summary>
    /// A panel load that keeps the last good data (<see cref="DisplayContentCache.LastGoodLifetime"/>) and serves it
    /// when a later load fails or times out; only a panel that never loaded shows as unavailable.
    /// </summary>
    private Task<PanelData> CachedAsync(string key, TimeSpan lifetime, Func<CancellationToken, Task<PanelData>> load, CancellationToken ct) =>
        CachedWithLastGoodAsync(key, lifetime, load, data => data.Failed, ct);

    private Task<T> CachedWithLastGoodAsync<T>(string key, TimeSpan lifetime, Func<CancellationToken, Task<T>> load, Func<T, bool> failed,
        CancellationToken ct)
    {
        var lastGood = DisplayContentCache.LastGood(key);
        async Task<T> LoadWithFallback(CancellationToken token)
        {
            var value = await load(token);
            try
            {
                if (!failed(value))
                {
                    await cache.SetAsync(lastGood, JsonSerializer.Serialize(value, DisplayContentCache.Json),
                        DisplayContentCache.Lifetime(DisplayContentCache.LastGoodLifetime), cancellationToken: token);
                    return value;
                }
                var json = await cache.GetOrCreateAsync(lastGood, _ => ValueTask.FromResult<string?>(null), ReadOnly,
                    cancellationToken: token);
                if (json is not null && JsonSerializer.Deserialize<T>(json, DisplayContentCache.Json) is { } stale)
                {
                    logger.LogWarning("Serving the last good display content {Key} after a failed read.", key);
                    return stale;
                }
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(e, "The last good display content {Key} could not be read or written.", lastGood);
            }
            return value;
        }
        return CachedCoreAsync(key, lifetime, LoadWithFallback, failed, ct);
    }

    /// <summary>Reads an entry without creating one: the factory's null is never stored.</summary>
    private static readonly HybridCacheEntryOptions ReadOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite
    };

    /// <summary>
    /// Shares one load per key across screens (HybridCache stampede protection, local and distributed). A failed
    /// result is not stored by the factory but set separately with the short failure lifetime. Values are stored as
    /// JSON strings so the module cache serializer's reference metadata never meets positional records. When the
    /// cache itself fails, the value is loaded directly.
    /// </summary>
    private async Task<T> CachedCoreAsync<T>(string key, TimeSpan lifetime, Func<CancellationToken, Task<T>> load,
        Func<T, bool> failed, CancellationToken ct)
    {
        string json;
        try
        {
            json = await cache.GetOrCreateAsync(key, async token =>
            {
                var value = await load(token);
                if (failed(value)) throw new FailedLoadException(value!);
                return JsonSerializer.Serialize(value, DisplayContentCache.Json);
            }, DisplayContentCache.Lifetime(lifetime), cancellationToken: ct);
        }
        catch (FailedLoadException e)
        {
            var value = (T)e.Value;
            try
            {
                await cache.SetAsync(key, JsonSerializer.Serialize(value, DisplayContentCache.Json),
                    DisplayContentCache.Lifetime(DisplayContentCache.FailureLifetime), cancellationToken: ct);
            }
            catch (Exception setFailure) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(setFailure, "Caching the failed display content {Key} failed.", key);
            }
            return value;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not FailedLoadException)
        {
            logger.LogWarning(e, "The display content cache failed for {Key}; loading directly.", key);
            return await load(ct);
        }
        return JsonSerializer.Deserialize<T>(json, DisplayContentCache.Json)!;
    }

    private sealed class FailedLoadException(object value) : Exception("The display content dependency failed.")
    {
        public object Value { get; } = value;
    }

    /// <summary>Statistics' durationBelow: a "better than" threshold keeps times strictly under the value.</summary>
    private static string? ThresholdBelow(DisplayThresholdDTO? threshold) =>
        threshold is { Direction: DisplayThresholdDirection.Better } ? Seconds(threshold.Seconds) : null;

    /// <summary>Statistics' durationAbove: a "worse than" threshold keeps times strictly over the value.</summary>
    private static string? ThresholdAbove(DisplayThresholdDTO? threshold) =>
        threshold is { Direction: DisplayThresholdDirection.Worse } ? Seconds(threshold.Seconds) : null;

    /// <summary>Statistics' excludeDernyPaced: sent only when the panel hides derny-paced times.</summary>
    private static string? ExcludeDernyPaced(DisplayPanelSettingsDTO settings) => settings.ExcludeDernyPaced == true ? "true" : null;

    /// <summary>"true" when the panel shows the column (Statistics then adds the rider's value), otherwise left out.</summary>
    private static string? Shows(DisplayPanelSettingsDTO settings, DisplayResultColumn column) =>
        settings.Columns?.Contains(column) == true ? "true" : null;

    private static string Seconds(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static TimeSpan Duration(string text) => TimeSpan.Parse(text, CultureInfo.InvariantCulture);

    /// <summary>Round-trip UTC with an explicit +00:00 offset, as PublicFacilityStatisticsQuery formats it; the client URL-encodes.</summary>
    private static string? Bound(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
