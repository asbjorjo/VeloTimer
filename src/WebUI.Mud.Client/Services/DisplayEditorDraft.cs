using System.Text.Json;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The info-screen editor's mutable copy of a <see cref="DisplayDraftDTO"/>. Fixed-window periods are edited as
/// whole local dates in the display's time zone (the end date inclusive) and sent as UTC bounds, per the repository
/// time conventions. <see cref="Signature"/> changes with every edit that changes the saved draft.
/// </summary>
public sealed class DisplayEditorDraft
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Guid FacilityId { get; set; }
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsEnabled { get; set; }
    public DisplayTheme Theme { get; set; } = DisplayTheme.Light;
    public DisplayLanguage Language { get; set; } = DisplayLanguage.English;
    public string TimeZone { get; set; } = DisplayLimits.DefaultTimeZone;
    public int SeasonStartMonth { get; set; } = DisplayLimits.DefaultSeasonStartMonth;
    public int SeasonEndMonth { get; set; } = DisplayLimits.DefaultSeasonEndMonth;
    public int RefreshSeconds { get; set; } = DisplayLimits.DefaultRefreshSeconds;
    public DisplayHeaderDraft Header { get; set; } = new();
    public DisplayFooterDraft Footer { get; set; } = new();
    public List<DisplayPageDraft> Pages { get; set; } = [];

    public string Signature => JsonSerializer.Serialize(ToDto(), Json);

    /// <summary>A new display: disabled, defaults from the contract, the name as header title, no pages.</summary>
    /// <param name="timeZone">The facility's time zone; a new screen starts in it.</param>
    public static DisplayDraftDTO New(Guid facilityId, string name, string slug, string? timeZone = null) => new(
        facilityId, slug.Trim(), name.Trim(), false, DisplayTheme.Light, DisplayLanguage.English,
        string.IsNullOrWhiteSpace(timeZone) ? DisplayLimits.DefaultTimeZone : timeZone,
        DisplayLimits.DefaultSeasonStartMonth, DisplayLimits.DefaultSeasonEndMonth, DisplayLimits.DefaultRefreshSeconds,
        new(Title: name.Trim()), new(SponsorAssetIds: []), []);

    /// <summary>Lowercase letters and digits in hyphen-separated groups, as the slug rule wants.</summary>
    public static string SlugFrom(string? text)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var c in (text ?? "").Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD))
        {
            var mapped = c switch { 'æ' => "ae", 'ø' => "o", 'å' => "a", 'ß' => "ss", _ => null };
            if (mapped is not null) builder.Append(mapped);
            else if (c is >= 'a' and <= 'z' or >= '0' and <= '9') builder.Append(c);
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }
        var slug = builder.ToString().Trim('-');
        return slug.Length > DisplayLimits.MaximumSlugLength ? slug[..DisplayLimits.MaximumSlugLength].TrimEnd('-') : slug;
    }

    public static DisplayEditorDraft From(DisplayDraftDTO dto)
    {
        var zone = Zone(dto.TimeZone);
        return new()
        {
            FacilityId = dto.FacilityId,
            Slug = dto.Slug,
            Name = dto.Name,
            IsEnabled = dto.IsEnabled,
            Theme = dto.Theme,
            Language = dto.Language,
            TimeZone = dto.TimeZone,
            SeasonStartMonth = dto.SeasonStartMonth,
            SeasonEndMonth = dto.SeasonEndMonth,
            RefreshSeconds = dto.RefreshSeconds,
            Header = new()
            {
                Enabled = dto.Header.Enabled, LeftAssetId = dto.Header.LeftAssetId, Title = dto.Header.Title,
                TitleAssetId = dto.Header.TitleAssetId, Subtitle = dto.Header.Subtitle, RightAssetId = dto.Header.RightAssetId,
                ShowClock = dto.Header.ShowClock, Style = dto.Header.Style
            },
            Footer = new()
            {
                Enabled = dto.Footer.Enabled, Text = dto.Footer.Text, SponsorAssetIds = [.. dto.Footer.SponsorAssetIds ?? []],
                ShowUpdatedTime = dto.Footer.ShowUpdatedTime, ShowVeloTimeMark = dto.Footer.ShowVeloTimeMark,
                Style = dto.Footer.Style, ShowNotices = dto.Footer.ShowNotices
            },
            Pages = (dto.Pages ?? []).Select(page => new DisplayPageDraft
            {
                Id = page.Id, Layout = page.Layout, DurationSeconds = page.DurationSeconds, Title = page.Title,
                Panels = (page.Panels ?? []).OrderBy(panel => panel.Slot).Select(panel => DisplayPanelDraft.From(panel, zone)).ToList()
            }).ToList()
        };
    }

    public DisplayDraftDTO ToDto()
    {
        var zone = Zone(TimeZone);
        return new(FacilityId, Slug, Name, IsEnabled, Theme, Language, TimeZone, SeasonStartMonth, SeasonEndMonth, RefreshSeconds,
            new(Header.Enabled, Header.LeftAssetId, Blank(Header.Title), Header.TitleAssetId, Blank(Header.Subtitle), Header.RightAssetId, Header.ShowClock, Header.Style),
            new(Footer.Enabled, Blank(Footer.Text), Footer.SponsorAssetIds.ToArray(), Footer.ShowUpdatedTime, Footer.ShowVeloTimeMark, Footer.Style, Footer.ShowNotices),
            Pages.Select(page => new DisplayPageDTO(page.Layout, page.DurationSeconds,
                page.Panels.OrderBy(panel => panel.Slot).Select(panel => panel.ToDto(zone)).ToArray(), Blank(page.Title), page.Id)).ToArray());
    }

    /// <summary>The JSON path of a panel in <see cref="ToDto"/>, where panels are sent by slot.</summary>
    public string PanelPath(DisplayPageDraft page, DisplayPanelDraft panel) =>
        $"pages[{Pages.IndexOf(page)}].panels[{page.Panels.OrderBy(p => p.Slot).ToList().IndexOf(panel)}]";

    /// <summary>The display's zone, or UTC while the id is not a known one.</summary>
    public static TimeZoneInfo Zone(string? id) =>
        !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out var zone) ? zone : TimeZoneInfo.Utc;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

public sealed class DisplayHeaderDraft
{
    public bool Enabled { get; set; } = true;
    public Guid? LeftAssetId { get; set; }
    public string? Title { get; set; }
    public Guid? TitleAssetId { get; set; }
    public string? Subtitle { get; set; }
    public Guid? RightAssetId { get; set; }
    public bool ShowClock { get; set; }
    public DisplayBarStyle Style { get; set; } = DisplayBarStyle.Standard;
}

public sealed class DisplayFooterDraft
{
    public bool Enabled { get; set; } = true;
    public string? Text { get; set; }
    public List<Guid> SponsorAssetIds { get; set; } = [];
    public bool ShowUpdatedTime { get; set; } = true;
    public bool ShowVeloTimeMark { get; set; } = true;
    public DisplayBarStyle Style { get; set; } = DisplayBarStyle.Standard;
    public bool ShowNotices { get; set; } = true;
}

public sealed class DisplayPageDraft
{
    /// <summary>Stable render key while editing; not sent.</summary>
    public Guid Key { get; } = Guid.NewGuid();
    public Guid? Id { get; set; }
    public DisplayPageLayout Layout { get; set; } = DisplayPageLayout.Single;
    public int DurationSeconds { get; set; } = DisplayLimits.DefaultPageDurationSeconds;
    public string? Title { get; set; }
    /// <summary>Kept in slot order.</summary>
    public List<DisplayPanelDraft> Panels { get; set; } = [];

    public int SlotCount => DisplayLimits.SlotCount(Layout);
    public DisplayPanelDraft? At(int slot) => Panels.FirstOrDefault(panel => panel.Slot == slot);
    /// <summary>Panels whose slot the current layout does not have; saving refuses them until removed.</summary>
    public IEnumerable<DisplayPanelDraft> Hidden => Panels.Where(panel => panel.Slot >= SlotCount);

    public void Put(DisplayPanelDraft panel)
    {
        Panels.RemoveAll(existing => existing.Slot == panel.Slot && !ReferenceEquals(existing, panel));
        if (!Panels.Contains(panel)) Panels.Add(panel);
        Panels.Sort((a, b) => a.Slot.CompareTo(b.Slot));
    }
}

/// <summary>A panel with every kind's settings; <see cref="ToDto"/> sends only the fields of its kind.</summary>
public sealed class DisplayPanelDraft
{
    public static readonly DisplayResultColumn[] AllColumns = Enum.GetValues<DisplayResultColumn>();

    public Guid? Id { get; set; }
    public int Slot { get; set; }
    public DisplayPanelKind Kind { get; set; } = DisplayPanelKind.LatestResults;
    public string? Title { get; set; }
    public Guid? ItemId { get; set; }
    public DisplayPeriodKind PeriodKind { get; set; } = DisplayPeriodKind.Today;
    public int? Days { get; set; } = 7;
    /// <summary>First local date of a custom period.</summary>
    public DateTime? FromDate { get; set; }
    /// <summary>Local start time on <see cref="FromDate"/>; empty starts at midnight.</summary>
    public TimeSpan? FromTime { get; set; }
    /// <summary>Last local date of a custom period.</summary>
    public DateTime? ToDate { get; set; }
    /// <summary>Local end time on <see cref="ToDate"/> (exclusive); empty or midnight includes the whole day.</summary>
    public TimeSpan? ToTime { get; set; }
    public int? Rows { get; set; }
    public List<DisplayResultColumn> Columns { get; set; } = [DisplayResultColumn.Time, DisplayResultColumn.Speed];
    public DisplayLapMeasure Measure { get; set; } = DisplayLapMeasure.Laps;
    public int ColumnCount { get; set; } = 1;
    /// <summary>Challenge panel: which one, and what shows while it runs.</summary>
    public Guid? ChallengeId { get; set; }
    public DisplayChallengeView ChallengeView { get; set; } = DisplayChallengeView.Ranking;
    public bool ChallengeTeams { get; set; }
    public string? Text { get; set; }
    public Guid? AssetId { get; set; }
    public DisplayImageFit Fit { get; set; } = DisplayImageFit.Fit;
    public int? HighlightSeconds { get; set; }
    /// <summary>Hides the panel's title bar (title and period) on the screen.</summary>
    public bool HideTitle { get; set; }
    /// <summary>Latest results and leaderboards: leave out times ridden while a derny was on track.</summary>
    public bool ExcludeDernyPaced { get; set; }
    /// <summary>Latest results: mark the day's best time (stored inverted as hideBestOfDay).</summary>
    public bool ShowBestOfDay { get; set; } = true;
    /// <summary>Track map: what shows under each rider's name.</summary>
    public List<DisplayRiderValue> RiderValues { get; set; } = [];
    /// <summary>Null: no threshold (all results are shown).</summary>
    public DisplayThresholdDirection? ThresholdDirection { get; set; }
    public double? ThresholdSeconds { get; set; }

    // A loaded custom period's UTC bounds and the dates and times shown for them. A bound whose date and time fields
    // are unchanged is sent back as loaded, so a bound off the minute (set through the API), or one that lands in a
    // DST gap, survives unrelated saves instead of moving to the shown wall clock.
    private DateTimeOffset? _loadedFromUtc;
    private DateTimeOffset? _loadedToUtc;
    private DateTime? _loadedFromDate;
    private DateTime? _loadedToDate;
    private TimeSpan? _loadedFromTime;
    private TimeSpan? _loadedToTime;

    public bool HasItem => Kind is DisplayPanelKind.LatestResults or DisplayPanelKind.Leaderboard || HasRiderTimes;
    private bool HasRiderTimes => Kind == DisplayPanelKind.TrackMap && RiderValues.Contains(DisplayRiderValue.Time);
    public bool HasPeriod => Kind is DisplayPanelKind.Leaderboard or DisplayPanelKind.LapTotals or DisplayPanelKind.Activity;
    public bool HasColumns => Kind is DisplayPanelKind.LatestResults or DisplayPanelKind.Leaderboard;
    public bool HasThreshold => Kind is DisplayPanelKind.LatestResults or DisplayPanelKind.Leaderboard;
    public IEnumerable<DisplayResultColumn> ColumnChoices =>
        Kind == DisplayPanelKind.Leaderboard ? AllColumns.Where(column => !DisplayColumnRules.LatestResultsOnly(column)) : AllColumns;

    public void Toggle(DisplayResultColumn column, bool on)
    {
        Columns.Remove(column);
        if (on) Columns.Add(column);
        Columns.Sort();
    }

    public void Toggle(DisplayRiderValue value, bool on)
    {
        RiderValues.Remove(value);
        if (on) RiderValues.Add(value);
        RiderValues.Sort();
    }

    /// <summary>A detached copy for the panel drawer, so Cancel leaves the page untouched.</summary>
    public DisplayPanelDraft Copy()
    {
        var copy = (DisplayPanelDraft)MemberwiseClone();
        copy.Columns = [.. Columns];
        copy.RiderValues = [.. RiderValues];
        return copy;
    }

    public static DisplayPanelDraft From(DisplayPanelDTO panel, TimeZoneInfo zone)
    {
        var settings = panel.Settings ?? new();
        var draft = new DisplayPanelDraft
        {
            Id = panel.Id, Slot = panel.Slot, Kind = panel.Kind, Title = panel.Title, ItemId = settings.ItemId, Rows = settings.Rows,
            Measure = settings.Measure ?? DisplayLapMeasure.Laps, ColumnCount = settings.ColumnCount ?? 1, Text = settings.Text,
            AssetId = settings.AssetId, Fit = settings.Fit ?? DisplayImageFit.Fit, HighlightSeconds = settings.HighlightSeconds,
            ThresholdDirection = settings.Threshold?.Direction, ThresholdSeconds = settings.Threshold?.Seconds,
            HideTitle = settings.HideTitle == true,
            ExcludeDernyPaced = settings.ExcludeDernyPaced == true,
            ShowBestOfDay = settings.HideBestOfDay != true,
            ChallengeId = settings.ChallengeId, ChallengeView = settings.ChallengeView ?? DisplayChallengeView.Ranking, ChallengeTeams = settings.ChallengeTeams == true
        };
        if (settings.Columns is { } columns) draft.Columns = [.. columns];
        if (settings.RiderValues is { } values) draft.RiderValues = [.. values];
        if (settings.Period is { } period)
        {
            draft.PeriodKind = period.Kind;
            if (period.Days is { } days) draft.Days = days;
            if (period.FromUtc is { } from)
            {
                var local = TimeZoneInfo.ConvertTime(from, zone).DateTime;
                draft.FromDate = draft._loadedFromDate = local.Date;
                draft.FromTime = draft._loadedFromTime = Minutes(local.TimeOfDay);
                draft._loadedFromUtc = from;
            }
            if (period.ToUtc is { } to)
            {
                // An end at local midnight shows as the whole previous day; any other end shows its date and time.
                var local = TimeZoneInfo.ConvertTime(to, zone).DateTime;
                var midnight = local.TimeOfDay == TimeSpan.Zero;
                draft.ToDate = draft._loadedToDate = midnight ? local.Date.AddDays(-1) : local.Date;
                draft.ToTime = draft._loadedToTime = midnight ? null : Minutes(local.TimeOfDay);
                draft._loadedToUtc = to;
            }
        }
        return draft;
    }

    public DisplayPanelDTO ToDto(TimeZoneInfo zone)
    {
        var settings = Kind switch
        {
            DisplayPanelKind.LatestResults => new DisplayPanelSettingsDTO(ItemId: ItemId, Rows: Rows, Columns: Columns.ToArray(),
                HighlightSeconds: HighlightSeconds, Threshold: Threshold, HideBestOfDay: ShowBestOfDay ? null : true),
            DisplayPanelKind.Leaderboard => new DisplayPanelSettingsDTO(ItemId: ItemId, Period: Period(zone), Rows: Rows,
                Columns: Columns.Where(column => !DisplayColumnRules.LatestResultsOnly(column)).ToArray(), Threshold: Threshold),
            DisplayPanelKind.LapTotals => new DisplayPanelSettingsDTO(Period: Period(zone), Rows: Rows, Measure: Measure, ColumnCount: ColumnCount),
            DisplayPanelKind.Challenge => new DisplayPanelSettingsDTO(Rows: Rows, ColumnCount: ColumnCount, ChallengeId: ChallengeId, ChallengeView: ChallengeView,
                ChallengeTeams: ChallengeTeams ? true : null),
            DisplayPanelKind.Activity => new DisplayPanelSettingsDTO(Period: Period(zone)),
            DisplayPanelKind.Text => new DisplayPanelSettingsDTO(Text: Text),
            DisplayPanelKind.Image => new DisplayPanelSettingsDTO(AssetId: AssetId, Fit: Fit),
            DisplayPanelKind.TrackMap => new DisplayPanelSettingsDTO(ItemId: HasRiderTimes ? ItemId : null,
                RiderValues: RiderValues.Count > 0 ? RiderValues.ToArray() : null),
            _ => new DisplayPanelSettingsDTO()
        };
        settings = settings with { HideTitle = HideTitle ? true : null };
        if (HasThreshold) settings = settings with { ExcludeDernyPaced = ExcludeDernyPaced ? true : null };
        return new(Slot, Kind, settings, string.IsNullOrWhiteSpace(Title) ? null : Title, Id);
    }

    /// <summary>
    /// The threshold to send: none when off. A direction without seconds is sent with 0 so the server's out_of_range
    /// error lands on the seconds field instead of the threshold quietly switching off.
    /// </summary>
    private DisplayThresholdDTO? Threshold => ThresholdDirection is { } direction
        ? new DisplayThresholdDTO(direction, ThresholdSeconds ?? 0)
        : null;

    private DisplayPeriodDTO Period(TimeZoneInfo zone) => PeriodKind switch
    {
        DisplayPeriodKind.LastNDays => new(PeriodKind, Days: Days),
        DisplayPeriodKind.FixedWindow => new(PeriodKind,
            FromUtc: _loadedFromUtc is { } from && FromDate == _loadedFromDate && FromTime == _loadedFromTime
                ? from : Wall(FromDate, FromTime, zone),
            ToUtc: _loadedToUtc is { } to && ToDate == _loadedToDate && ToTime == _loadedToTime
                ? to : ToTime is { } end && end != TimeSpan.Zero ? Wall(ToDate, end, zone) : Wall(ToDate?.AddDays(1), null, zone)),
        _ => new(PeriodKind)
    };

    /// <summary>Whole minutes of a time of day, or null at midnight (an empty time picker).</summary>
    private static TimeSpan? Minutes(TimeSpan time)
    {
        var minutes = TimeSpan.FromMinutes(Math.Floor(time.TotalMinutes));
        return minutes == TimeSpan.Zero ? null : minutes;
    }

    /// <summary>The local midnight of a date in the zone as a UTC instant; a midnight in a DST gap moves an hour on.</summary>
    public static DateTimeOffset? Midnight(DateTime? date, TimeZoneInfo zone) => Wall(date, null, zone);

    /// <summary>
    /// A local date and time of day (midnight when empty) in the zone as a UTC instant. A wall clock in a DST gap moves
    /// on past the gap in 30-minute steps; a repeated one takes its first (earlier) occurrence.
    /// </summary>
    public static DateTimeOffset? Wall(DateTime? date, TimeSpan? time, TimeZoneInfo zone)
    {
        if (date is not { } value) return null;
        var local = DateTime.SpecifyKind(value.Date + (time ?? TimeSpan.Zero), DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
