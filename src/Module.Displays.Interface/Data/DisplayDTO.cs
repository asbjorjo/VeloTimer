namespace VeloTime.Module.Displays.Interface.Data;

/// <summary>
/// Top bar. Asset ids reference <see cref="DisplayAssetDTO"/>; a title asset replaces the title text. Style sets the
/// bar's background independent of the display theme.
/// </summary>
public sealed record DisplayHeaderDTO(
    bool Enabled = true,
    Guid? LeftAssetId = null,
    string? Title = null,
    Guid? TitleAssetId = null,
    string? Subtitle = null,
    Guid? RightAssetId = null,
    bool ShowClock = false,
    DisplayBarStyle Style = DisplayBarStyle.Standard);

/// <summary>ShowNotices shows the facility's active notices in the footer, in place of its text (and as a bar of its own
/// when the footer is off).</summary>
public sealed record DisplayFooterDTO(
    bool Enabled = true,
    string? Text = null,
    IReadOnlyList<Guid>? SponsorAssetIds = null,
    bool ShowUpdatedTime = true,
    bool ShowVeloTimeMark = true,
    DisplayBarStyle Style = DisplayBarStyle.Standard,
    bool ShowNotices = true);

/// <summary>
/// A period resolved at request time in the display's time zone. <c>Days</c> is used only by <c>lastNDays</c>;
/// <c>FromUtc</c> (inclusive) and <c>ToUtc</c> (exclusive) only by <c>fixedWindow</c>.
/// </summary>
public sealed record DisplayPeriodDTO(
    DisplayPeriodKind Kind,
    int? Days = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null);

/// <summary>
/// Shows only results better (a shorter time) or worse (a longer time) than <c>Seconds</c>, e.g. 200 m results better
/// than 12 s. On a leaderboard it applies to each rider's best in the period.
/// </summary>
public sealed record DisplayThresholdDTO(DisplayThresholdDirection Direction, double Seconds);

/// <summary>
/// Kind-specific panel settings. Fields that do not apply to the panel's kind are cleared on save; missing optional
/// fields get the kind's defaults. See api/displays-contract.md for the per-kind table. HideTitle applies to every
/// kind: true hides the panel's title bar (title and period) on the screen; false is stored as null.
/// ExcludeDernyPaced (latest results and leaderboards): true leaves out times ridden while a derny was on track, so a
/// leaderboard ranks each rider's best unpaced time; false is stored as null.
/// HideBestOfDay (latest results): true stops marking the day's best time; false is stored as null.
/// RiderValues (track map): what is written under each rider's name, in this order; none is stored as null. ItemId is
/// the item of the <c>time</c> value.
/// ChallengeId and ChallengeView (challenge): which challenge, and what to show of it while it runs. ChallengeTeams ranks its teams
/// instead of the riders, where it has teams.
/// </summary>
public sealed record DisplayPanelSettingsDTO(
    Guid? ItemId = null,
    DisplayPeriodDTO? Period = null,
    int? Rows = null,
    IReadOnlyList<DisplayResultColumn>? Columns = null,
    DisplayLapMeasure? Measure = null,
    int? ColumnCount = null,
    string? Text = null,
    Guid? AssetId = null,
    DisplayImageFit? Fit = null,
    int? HighlightSeconds = null,
    DisplayThresholdDTO? Threshold = null,
    bool? HideTitle = null,
    bool? ExcludeDernyPaced = null,
    bool? HideBestOfDay = null,
    IReadOnlyList<DisplayRiderValue>? RiderValues = null,
    Guid? ChallengeId = null,
    DisplayChallengeView? ChallengeView = null,
    bool? ChallengeTeams = null);

/// <summary>Slot is zero-based and below the page layout's slot count.</summary>
public sealed record DisplayPanelDTO(
    int Slot,
    DisplayPanelKind Kind,
    DisplayPanelSettingsDTO Settings,
    string? Title = null,
    Guid? Id = null);

/// <summary>Pages are shown in list order; Title replaces the header title while the page is shown.</summary>
public sealed record DisplayPageDTO(
    DisplayPageLayout Layout,
    int DurationSeconds,
    IReadOnlyList<DisplayPanelDTO> Panels,
    string? Title = null,
    Guid? Id = null);

/// <summary>The editable configuration of a display: the create, update, duplicate and preview body.</summary>
public sealed record DisplayDraftDTO(
    Guid FacilityId,
    string Slug,
    string Name,
    bool IsEnabled,
    DisplayTheme Theme,
    DisplayLanguage Language,
    string TimeZone,
    int SeasonStartMonth,
    int SeasonEndMonth,
    int RefreshSeconds,
    DisplayHeaderDTO Header,
    DisplayFooterDTO Footer,
    IReadOnlyList<DisplayPageDTO> Pages);

public sealed record UpdateDisplayRequest(long ExpectedVersion, DisplayDraftDTO Display);

/// <summary>Copies a display under a new slug; Name defaults to the source name with " (copy)".</summary>
public sealed record DuplicateDisplayRequest(string Slug, string? Name = null);

/// <summary>
/// LastSeenUtc is when a screen last fetched the display's public content (best effort, from the shared cache, kept
/// 30 days and recorded at most every few seconds); null when never seen or unknown. ScreenKey is the facility's secret
/// for screen links, null when the secret link is off (<see cref="FacilityScreenAccessDTO"/>).
/// </summary>
public sealed record DisplayAdministrationDTO(
    Guid Id,
    long Version,
    DisplayDraftDTO Display,
    DateTimeOffset UpdatedAtUtc,
    string? UpdatedBy,
    DateTimeOffset? LastSeenUtc = null,
    string? ScreenKey = null);

/// <summary>
/// List row: no pages. LastSeenUtc and ScreenKey: see <see cref="DisplayAdministrationDTO"/>. IsRestricted: the
/// facility limits who may open its screens.
/// </summary>
public sealed record DisplaySummaryDTO(
    Guid Id,
    Guid FacilityId,
    string Slug,
    string Name,
    bool IsEnabled,
    int PageCount,
    long Version,
    DateTimeOffset UpdatedAtUtc,
    string? UpdatedBy,
    DateTimeOffset? LastSeenUtc = null,
    bool IsRestricted = false,
    string? ScreenKey = null);

/// <summary>Anonymous projection of an enabled display: no author data.</summary>
public sealed record PublicDisplayDTO(
    Guid Id,
    long Version,
    Guid FacilityId,
    string Slug,
    string Name,
    DisplayTheme Theme,
    DisplayLanguage Language,
    string TimeZone,
    int SeasonStartMonth,
    int SeasonEndMonth,
    int RefreshSeconds,
    DisplayHeaderDTO Header,
    DisplayFooterDTO Footer,
    IReadOnlyList<DisplayPageDTO> Pages,
    DateTimeOffset UpdatedAtUtc);

/// <summary>An uploaded image. SizeBytes and Sha256 describe the stored (sanitized) bytes.</summary>
public sealed record DisplayAssetDTO(
    Guid Id,
    string Name,
    string ContentType,
    int SizeBytes,
    int Width,
    int Height,
    string Sha256,
    DateTimeOffset UploadedAtUtc);

/// <summary>
/// Base64 upload of at most <see cref="DisplayLimits.MaximumAssetBytes"/> decoded bytes. The type is detected from
/// the content; a declared ContentType that disagrees is refused.
/// </summary>
public sealed record UploadDisplayAssetRequest(string Name, string Data, string? ContentType = null);

/// <summary>Sanitized is true when SVG content was removed; Removed lists what, for the editor note.</summary>
public sealed record DisplayAssetUploadDTO(DisplayAssetDTO Asset, bool Sanitized, IReadOnlyList<string> Removed);

public sealed record RenameDisplayAssetRequest(string Name);

/// <summary>A display that references an asset; returned in the 409 body when deleting an asset in use.</summary>
public sealed record DisplayReferenceDTO(Guid Id, string Slug, string Name);
