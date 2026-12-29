namespace VeloTime.Module.Displays.Interface.Data;

/// <summary>
/// The composed content of one display: its configuration plus live panel data, as rendered by the screen and the
/// admin preview. Times are UTC and quantities SI (durations as TimeSpan, distances in metres, speeds in metres per
/// second); the UI converts and localizes. A preview has <c>Id = Guid.Empty</c>, <c>Version = 0</c> and
/// <c>IsPreview = true</c>; its pages and panels without an id get placeholder ids (see api/displays-contract.md).
/// <c>GeneratedAtUtc</c> is the composition time and is excluded from the public ETag. <c>IsInactive</c> is true when
/// Info screens (or Website) are not in effect at the facility: a saved screen then has no pages and no facility name,
/// and a preview keeps its pages so editors can keep working (docs/facility-subscription-plan.md).
/// </summary>
public sealed record DisplayContentDTO(
    Guid Id,
    long Version,
    string Slug,
    string Name,
    DisplayTheme Theme,
    DisplayLanguage Language,
    int RefreshSeconds,
    string TimeZone,
    DisplayContentFacilityDTO Facility,
    DisplayHeaderDTO Header,
    DisplayFooterDTO Footer,
    IReadOnlyList<DisplayContentPageDTO> Pages,
    DateTimeOffset GeneratedAtUtc,
    bool IsPreview = false,
    bool IsInactive = false,
    IReadOnlyList<DisplayNoticeDTO>? Notices = null);

/// <summary>
/// A notice about the display's facility that is active at composition time and addressed to everyone, in the display's
/// language, most severe first (Notifications facility scope, issue #213). Empty when the footer's ShowNotices is off,
/// when the screen is inactive, and when Notifications cannot be reached and no last good list is known.
/// </summary>
public sealed record DisplayNoticeDTO(Guid Id, DisplayNoticeSeverity Severity, string Title, string Body);

/// <summary>Name and Sport are null when Facilities could not be reached or no longer knows the facility. Sport is the
/// facility's current Facilities <c>SportType</c> name (docs/multi-sport-plan.md); the screen words follow it.</summary>
public sealed record DisplayContentFacilityDTO(Guid Id, string? Name, string? Sport = null);

/// <summary>Pages in rotation order (Order is zero-based); Title replaces the header title while shown.</summary>
public sealed record DisplayContentPageDTO(
    Guid Id,
    int Order,
    string? Title,
    int DurationSeconds,
    DisplayPageLayout Layout,
    IReadOnlyList<DisplayContentPanelDTO> Panels);

/// <summary>
/// One panel by slot, with its normalised settings echoed and the composed data for its kind: exactly one of
/// LatestResults, Leaderboard, LapTotals, Activity, Text, Image, Conditions, TrackMap or Challenge is set when Status is <c>ok</c>, none otherwise, except
/// that LapTotals (with IsAvailable false) is also set for notConfigured/noDefaultLapItem.
/// Period is the resolved period of period-based kinds (leaderboard, lapTotals, activity), also when not ok.
/// ItemName is the Statistics item's name for item-based kinds (latestResults, leaderboard) and for a trackMap that
/// shows the riders' times, when known.
/// </summary>
public sealed record DisplayContentPanelDTO(
    Guid Id,
    int Slot,
    DisplayPanelKind Kind,
    string? Title,
    DisplayPanelSettingsDTO Settings,
    DisplayPanelStatus Status,
    DisplayPanelStatusReason? Reason = null,
    DisplayResolvedPeriodDTO? Period = null,
    string? ItemName = null,
    DisplayLatestResultsDTO? LatestResults = null,
    DisplayLeaderboardDTO? Leaderboard = null,
    DisplayLapTotalsDTO? LapTotals = null,
    DisplayActivityDTO? Activity = null,
    DisplayTextDTO? Text = null,
    DisplayImageDTO? Image = null,
    DisplayConditionsDTO? Conditions = null,
    DisplayTrackMapDTO? TrackMap = null,
    DisplayChallengeDTO? Challenge = null);

/// <summary>
/// A period resolved to UTC bounds <c>[FromUtc, ToUtc)</c> in the display's time zone at request time; a null bound
/// is open (allTime has neither). Days echoes lastNDays. SeasonStartYear and SeasonEndYear are set for season and
/// previousSeason (equal when the season does not span a year end), so the UI can show "2026/27".
/// </summary>
public sealed record DisplayResolvedPeriodDTO(
    DisplayPeriodKind Kind,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc,
    int? Days = null,
    int? SeasonStartYear = null,
    int? SeasonEndYear = null);

/// <summary>
/// Newest first. IsNew is true when the entry ended within the panel's highlightSeconds of GeneratedAtUtc. IsBirthday is
/// true on the rider's birthday in the display's time zone when the rider shows a birthday flag (issue #406).
/// IsBestOfDay is true when the entry is the fastest public time of the item at the facility today in the display's time
/// zone (ties all count), unless the panel's hideBestOfDay is set. DernyPaced is true on a time ridden while a
/// derny was on track; the screen marks it.
/// </summary>
public sealed record DisplayLatestResultsDTO(IReadOnlyList<DisplayLatestResultRowDTO> Rows);

/// <summary>SplitDurations are a Multi item's splits in completion order; empty for Simple items.</summary>
public sealed record DisplayLatestResultRowDTO(
    Guid EntryId,
    string ProfileName,
    TimeSpan Duration,
    double SpeedMetresPerSecond,
    double? DistanceMetres,
    DateTimeOffset TimeEndUtc,
    IReadOnlyList<TimeSpan> SplitDurations,
    bool IsNew,
    bool IsBirthday = false,
    bool IsBestOfDay = false,
    bool DernyPaced = false)
{
    /// <summary>A Simple item's intermediate times in passing order (the 100 m of a 200 m); empty for Multi items and
    /// items without intermediate points.</summary>
    public IReadOnlyList<DisplayIntermediateTimeDTO> Intermediates { get; init; } = [];

    /// <summary>The rider's best time of the item at the facility today in the display's time zone (derny filter applies,
    /// threshold does not), when the panel shows the <c>dayBest</c> column and the result is from today; otherwise null.</summary>
    public TimeSpan? RiderDayBest { get; init; }

    /// <summary>The rider's laps at the facility today (display time zone) up to this result: a running count, when the
    /// panel shows the <c>lapsToday</c> column, the result is from today and the facility's lap is known; otherwise null.</summary>
    public long? RiderLapCount { get; init; }
}

/// <summary>Time from a result's start to an intermediate point, and the distance ridden to it in metres when known.</summary>
public sealed record DisplayIntermediateTimeDTO(double? DistanceMetres, TimeSpan Elapsed);

/// <summary>Best entry per rider in the period; Rank is a competition rank (1, 1, 3). IsBirthday and DernyPaced as on latest results.</summary>
public sealed record DisplayLeaderboardDTO(IReadOnlyList<DisplayLeaderboardRowDTO> Rows);

public sealed record DisplayLeaderboardRowDTO(
    int Rank,
    Guid EntryId,
    string ProfileName,
    TimeSpan Duration,
    double SpeedMetresPerSecond,
    DateTimeOffset TimeEndUtc,
    bool IsBirthday = false,
    bool DernyPaced = false);

/// <summary>
/// Lap count and distance per rider for the facility's default lap item, ranked by Measure. IsAvailable is false
/// (and the panel status notConfigured with reason noDefaultLapItem) when the facility has no default lap item.
/// </summary>
public sealed record DisplayLapTotalsDTO(bool IsAvailable, DisplayLapMeasure Measure, IReadOnlyList<DisplayLapTotalsRowDTO> Rows);

/// <summary>IsBirthday as on latest results.</summary>
public sealed record DisplayLapTotalsRowDTO(int Rank, string ProfileName, long LapCount, double DistanceMetres, bool IsBirthday = false);

/// <summary>
/// Public riding activity at the facility in the period: ActiveNow counts riders whose session in the period had a
/// passing within ActiveWindow; Sessions, Riders and DistanceMetres (metres) cover the period up to now.
/// </summary>
public sealed record DisplayActivityDTO(int ActiveNow, int Sessions, int Riders, double DistanceMetres, TimeSpan ActiveWindow);

/// <summary>
/// The facility's atmospheric conditions now, from the Conditions API (api/conditions-contract.md), in SI units: pascal,
/// kelvin, relative humidity as a fraction, m/s, degrees, kg/m³. Indoors <see cref="Temperature"/> is the hall's typical
/// value and the density is estimated from it. The credit is required wherever the data is shown (CC BY 4.0).
/// </summary>
public sealed record DisplayConditionsDTO(
    bool Indoor,
    DateTimeOffset UpdatedAt,
    double? AirDensity,
    bool AirDensityEstimated,
    double? AirDensityMean,
    double? Pressure,
    double? PressureSeaLevel,
    double? Temperature,
    double? RelativeHumidity,
    double? OutsideTemperature,
    double? WindSpeed,
    double? WindFromDirection,
    string? Credit,
    string? CreditUrl);

/// <summary>
/// The tracks a live track map draws: every layout the facility runs now that has an outline. The riders are not part of
/// the content; the screen follows them on the facility's live stream (api/rider-sessions-contract.md).
/// </summary>
public sealed record DisplayTrackMapDTO(IReadOnlyList<DisplayTrackDTO> Tracks);

/// <summary>
/// One layout. Outline holds <c>[longitude, latitude]</c> pairs in riding direction from the lap line; its drawn length
/// stands for LapLengthMetres. A Closed track joins its last point back to the first.
/// </summary>
public sealed record DisplayTrackDTO(Guid LayoutId, bool Closed, double LapLengthMetres, IReadOnlyList<double[]> Outline,
    IReadOnlyList<DisplayTrackPointDTO> Points);

/// <summary>A course point, OffsetMetres from the lap line along the layout. Timed: it has a timing loop now.</summary>
public sealed record DisplayTrackPointDTO(Guid Id, string Name, double OffsetMetres, bool Timed);

/// <summary>
/// A challenge, from the Challenges API (api/challenges-contract.md). Both names travel, so the screen picks its own
/// language. Goals are easiest first. RiderCount and ReachedCount may count private riders; Rows never name
/// them. Rows are empty before the start. TeamCount is set when Rows are teams, whose names then are the ProfileNames.
/// </summary>
public sealed record DisplayChallengeDTO(
    DisplayChallengeState State,
    string EnglishName,
    string NorwegianName,
    DisplayChallengeMetric Metric,
    string? ItemName,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    IReadOnlyList<DisplayChallengeGoalDTO> Goals,
    int RiderCount,
    IReadOnlyList<DisplayChallengeRowDTO> Rows,
    int? TeamCount = null);

/// <summary>Target is in the metric's unit; ReachedCount includes riders who went on to a harder goal.</summary>
public sealed record DisplayChallengeGoalDTO(double Target, int ReachedCount);

/// <summary>Rank is a competition rank (1, 1, 3); GoalLevel is the highest goal reached, 0 for none.</summary>
public sealed record DisplayChallengeRowDTO(int Rank, string ProfileName, double Score, int GoalLevel);

/// <summary>Panel text: bold (**), italic (*) and line breaks are rendered by the UI.</summary>
public sealed record DisplayTextDTO(string Text);

/// <summary>Image asset, served by GET /api/displays/assets/{AssetId}.</summary>
public sealed record DisplayImageDTO(Guid AssetId, DisplayImageFit Fit);
