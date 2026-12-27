using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VeloTime.Module.Displays.Interface;

/// <summary>Stable string-only enum encoding, independent of host serializer options.</summary>
public sealed class DisplayEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly Dictionary<T, string> Names = Enum.GetValues<T>().ToDictionary(value => value,
        value => typeof(T).GetField(value.ToString())!.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name);

    public static string Code(T value) =>
        Names.TryGetValue(value, out var name) ? name : throw new JsonException($"Invalid {typeof(T).Name} value.");

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            foreach (var pair in Names)
                if (pair.Value == reader.GetString()) return pair.Key;
        throw new JsonException($"Invalid {typeof(T).Name} code.");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Code(value));
}

[JsonConverter(typeof(DisplayEnumConverter<DisplayTheme>))]
public enum DisplayTheme
{
    [JsonStringEnumMemberName("light")] Light = 1,
    [JsonStringEnumMemberName("dark")] Dark = 2
}

/// <summary>The severity of a facility notice shown on a screen (mirrors the Notifications severities).</summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayNoticeSeverity>))]
public enum DisplayNoticeSeverity
{
    [JsonStringEnumMemberName("info")] Info = 1,
    [JsonStringEnumMemberName("warning")] Warning = 2,
    [JsonStringEnumMemberName("error")] Error = 3
}

/// <summary>
/// Background of the header or footer bar. <c>standard</c> keeps the bar's usual look (a dark header in both themes; a
/// footer in the theme's surface colour); <c>light</c> and <c>dark</c> fix it regardless of the display theme, e.g. so
/// a dark logo stays visible on a light bar.
/// </summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayBarStyle>))]
public enum DisplayBarStyle
{
    [JsonStringEnumMemberName("standard")] Standard = 1,
    [JsonStringEnumMemberName("light")] Light = 2,
    [JsonStringEnumMemberName("dark")] Dark = 3
}

[JsonConverter(typeof(DisplayEnumConverter<DisplayLanguage>))]
public enum DisplayLanguage
{
    [JsonStringEnumMemberName("en")] English = 1,
    [JsonStringEnumMemberName("nb-NO")] NorwegianBokmal = 2
}

/// <summary>A page's panel grid. The slot count is <see cref="DisplayLimits.SlotCount"/>.</summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayPageLayout>))]
public enum DisplayPageLayout
{
    [JsonStringEnumMemberName("single")] Single = 1,
    [JsonStringEnumMemberName("twoColumns")] TwoColumns = 2,
    [JsonStringEnumMemberName("threeColumns")] ThreeColumns = 3,
    [JsonStringEnumMemberName("grid2x2")] Grid2x2 = 4
}

[JsonConverter(typeof(DisplayEnumConverter<DisplayPanelKind>))]
public enum DisplayPanelKind
{
    [JsonStringEnumMemberName("latestResults")] LatestResults = 1,
    [JsonStringEnumMemberName("leaderboard")] Leaderboard = 2,
    [JsonStringEnumMemberName("lapTotals")] LapTotals = 3,
    [JsonStringEnumMemberName("activity")] Activity = 4,
    [JsonStringEnumMemberName("text")] Text = 5,
    [JsonStringEnumMemberName("image")] Image = 6,
    /// <summary>The facility's atmospheric conditions now (docs/atmospheric-conditions-plan.md, phase 2).</summary>
    [JsonStringEnumMemberName("conditions")] Conditions = 7,
    /// <summary>The riders on track, live on the outline of the facility's layouts (docs/track-map-plan.md, "Live track map").</summary>
    [JsonStringEnumMemberName("trackMap")] TrackMap = 8,
    /// <summary>A challenge's ranking or goals, and its winners once it is over (docs/challenges-plan.md, phase 3).</summary>
    [JsonStringEnumMemberName("challenge")] Challenge = 9
}

/// <summary>What a challenge panel shows while the challenge runs. Afterwards both show the winners.</summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayChallengeView>))]
public enum DisplayChallengeView
{
    [JsonStringEnumMemberName("ranking")] Ranking = 1,
    /// <summary>How many have reached each goal, and how far each rider is towards the last one.</summary>
    [JsonStringEnumMemberName("goals")] Goals = 2
}

[JsonConverter(typeof(DisplayEnumConverter<DisplayChallengeState>))]
public enum DisplayChallengeState
{
    [JsonStringEnumMemberName("upcoming")] Upcoming = 1,
    [JsonStringEnumMemberName("running")] Running = 2,
    /// <summary>Over, but late rides and corrections still count.</summary>
    [JsonStringEnumMemberName("settling")] Settling = 3,
    [JsonStringEnumMemberName("final")] Final = 4
}

/// <summary>What a challenge counts, and the unit of its scores and goals: laps, metres, days or seconds.</summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayChallengeMetric>))]
public enum DisplayChallengeMetric
{
    [JsonStringEnumMemberName("laps")] Laps = 1,
    [JsonStringEnumMemberName("distance")] Distance = 2,
    [JsonStringEnumMemberName("activeDays")] ActiveDays = 3,
    [JsonStringEnumMemberName("bestTime")] BestTime = 4
}

/// <summary>Resolved to UTC bounds on the server at request time, in the display's time zone.</summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayPeriodKind>))]
public enum DisplayPeriodKind
{
    [JsonStringEnumMemberName("today")] Today = 1,
    [JsonStringEnumMemberName("thisWeek")] ThisWeek = 2,
    [JsonStringEnumMemberName("thisMonth")] ThisMonth = 3,
    [JsonStringEnumMemberName("season")] Season = 4,
    [JsonStringEnumMemberName("previousSeason")] PreviousSeason = 5,
    [JsonStringEnumMemberName("allTime")] AllTime = 6,
    [JsonStringEnumMemberName("lastNDays")] LastNDays = 7,
    [JsonStringEnumMemberName("fixedWindow")] FixedWindow = 8
}

/// <summary>
/// Result table columns. <c>speed</c> shows speed or pace, following the facility's sport. <c>dayBest</c> (the rider's
/// best time of the panel's item today) and <c>lapsToday</c> (a running count of the rider's laps today up to the result) are for latest results only; "today"
/// is the day in the display's time zone.
/// </summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayResultColumn>))]
public enum DisplayResultColumn
{
    [JsonStringEnumMemberName("time")] Time = 1,
    [JsonStringEnumMemberName("speed")] Speed = 2,
    [JsonStringEnumMemberName("split")] Split = 3,
    [JsonStringEnumMemberName("clockTime")] ClockTime = 4,
    [JsonStringEnumMemberName("dayBest")] DayBest = 5,
    [JsonStringEnumMemberName("lapsToday")] LapsToday = 6
}

/// <summary>
/// What a live track map writes under each rider's name. <c>speed</c>: over their latest split. <c>time</c>: their latest
/// time for the panel's item, for as long as the live stream holds it (two minutes). <c>laps</c>: their laps this session.
/// </summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayRiderValue>))]
public enum DisplayRiderValue
{
    [JsonStringEnumMemberName("speed")] Speed = 1,
    [JsonStringEnumMemberName("time")] Time = 2,
    [JsonStringEnumMemberName("laps")] Laps = 3
}

/// <summary>Result threshold: <c>better</c> keeps times strictly below the value, <c>worse</c> strictly above.</summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayThresholdDirection>))]
public enum DisplayThresholdDirection
{
    [JsonStringEnumMemberName("better")] Better = 1,
    [JsonStringEnumMemberName("worse")] Worse = 2
}

[JsonConverter(typeof(DisplayEnumConverter<DisplayLapMeasure>))]
public enum DisplayLapMeasure
{
    [JsonStringEnumMemberName("laps")] Laps = 1,
    [JsonStringEnumMemberName("distance")] Distance = 2
}

[JsonConverter(typeof(DisplayEnumConverter<DisplayImageFit>))]
public enum DisplayImageFit
{
    [JsonStringEnumMemberName("fit")] Fit = 1,
    [JsonStringEnumMemberName("fill")] Fill = 2
}

/// <summary>Composition outcome of one panel; other panels are unaffected.</summary>
[JsonConverter(typeof(DisplayEnumConverter<DisplayPanelStatus>))]
public enum DisplayPanelStatus
{
    /// <summary>Composed; the kind's data field is set.</summary>
    [JsonStringEnumMemberName("ok")] Ok = 1,
    /// <summary>A dependency (Statistics) failed or refused the read; retried within a few seconds.</summary>
    [JsonStringEnumMemberName("unavailable")] Unavailable = 2,
    /// <summary>The panel cannot show data as configured (see the reason); the editor should flag it.</summary>
    [JsonStringEnumMemberName("notConfigured")] NotConfigured = 3
}

[JsonConverter(typeof(DisplayEnumConverter<DisplayPanelStatusReason>))]
public enum DisplayPanelStatusReason
{
    /// <summary>unavailable: Statistics failed, timed out or answered with an error.</summary>
    [JsonStringEnumMemberName("dependencyFailed")] DependencyFailed = 1,
    /// <summary>notConfigured: the item has no public Statistics configuration at the display's facility.</summary>
    [JsonStringEnumMemberName("itemNotAtFacility")] ItemNotAtFacility = 2,
    /// <summary>notConfigured: lap totals, but the facility has no default lap item.</summary>
    [JsonStringEnumMemberName("noDefaultLapItem")] NoDefaultLapItem = 3,
    /// <summary>notConfigured: activity over more than 31 days (or all time), which Statistics does not summarise.</summary>
    [JsonStringEnumMemberName("periodTooLong")] PeriodTooLong = 4,
    /// <summary>notConfigured: conditions, but the facility shows none (switched off, no map pin, or nothing fetched yet).</summary>
    [JsonStringEnumMemberName("noConditions")] NoConditions = 5,
    /// <summary>notConfigured: a track map, but no layout the facility runs now has an outline on the map.</summary>
    [JsonStringEnumMemberName("noTrackOutline")] NoTrackOutline = 6,
    /// <summary>notConfigured: a challenge that is gone, cancelled, or does not count the facility.</summary>
    [JsonStringEnumMemberName("challengeNotAvailable")] ChallengeNotAvailable = 7
}

/// <summary>Which result columns a panel kind may show.</summary>
public static class DisplayColumnRules
{
    /// <summary>Columns only latest results may show: splits and the rider's day (best time and laps today).</summary>
    public static bool LatestResultsOnly(DisplayResultColumn column) =>
        column is DisplayResultColumn.Split or DisplayResultColumn.DayBest or DisplayResultColumn.LapsToday;
}

public static class DisplayRoutes
{
    public const string Administration = "/api/admin/displays";
    public const string AdministrationItem = "/api/admin/displays/{id:guid}";
    public const string Duplicate = "/api/admin/displays/{id:guid}/duplicate";
    public const string Preview = "/api/admin/displays/preview";
    public const string Assets = "/api/admin/displays/assets";
    public const string AssetItem = "/api/admin/displays/assets/{id:guid}";
    /// <summary>Anonymous: a saved, enabled display by slug.</summary>
    public const string BySlug = "/api/displays/slug/{slug}";
    /// <summary>Anonymous: the composed content of an enabled display, with a strong ETag.</summary>
    public const string ContentBySlug = "/api/displays/slug/{slug}/content";
    /// <summary>Anonymous, inside the cluster only: who may open an enabled display (<see cref="Data.DisplayAccessRuleDTO"/>).</summary>
    public const string AccessBySlug = "/api/displays/slug/{slug}/access";
    /// <summary>Who may open the screens of one facility: read and replace.</summary>
    public const string FacilityAccess = "/api/admin/displays/facility-access/{facilityId:guid}";
    /// <summary>Anonymous: asset bytes, immutable per id.</summary>
    public const string AssetContent = "/api/displays/assets/{id:guid}";
    public const string FacilityDependencies = "/api/displays/references/facilities/{id:guid}/dependencies";

    public static string AccessBySlugPath(string slug) => $"/api/displays/slug/{Uri.EscapeDataString(slug)}/access";
    public static string FacilityAccessPath(Guid facilityId) => $"/api/admin/displays/facility-access/{facilityId}";
    public static string DisplayPath(Guid id) => $"/api/admin/displays/{id}";
    public static string AssetPath(Guid id) => $"/api/admin/displays/assets/{id}";
    public static string AssetContentPath(Guid id) => $"/api/displays/assets/{id}";
    public static string BySlugPath(string slug) => $"/api/displays/slug/{Uri.EscapeDataString(slug)}";
    public static string ContentBySlugPath(string slug) => $"/api/displays/slug/{Uri.EscapeDataString(slug)}/content";
}

public static class DisplayLimits
{
    /// <summary>At most this many facility notices show in a screen's notices strip.</summary>
    public const int MaximumNotices = 3;
    public const int MaximumNameLength = 100;
    public const int MaximumSlugLength = 64;
    public const int MaximumTitleLength = 100;
    public const int MaximumSubtitleLength = 200;
    public const int MaximumFooterTextLength = 200;
    public const int MaximumPanelTextLength = 1_000;
    public const int MaximumTimeZoneLength = 64;
    public const int MaximumPages = 20;
    public const int MaximumSponsorAssets = 6;
    public const int MinimumRefreshSeconds = 5;
    public const int MaximumRefreshSeconds = 120;
    public const int DefaultRefreshSeconds = 10;
    public const int MinimumPageDurationSeconds = 5;
    public const int MaximumPageDurationSeconds = 300;
    public const int DefaultPageDurationSeconds = 15;
    public const int DefaultSeasonStartMonth = 9;
    public const int DefaultSeasonEndMonth = 3;
    public const string DefaultTimeZone = "Europe/Oslo";
    public const int MaximumLastNDays = 366;
    public const int MaximumHighlightSeconds = 3_600;
    /// <summary>Largest result threshold in seconds (one day); thresholds keep millisecond precision.</summary>
    public const int MaximumThresholdSeconds = 86_400;
    public const int MinimumColumnCount = 1;
    public const int MaximumColumnCount = 3;
    /// <summary>Longest activity period Statistics summarises (GET /api/statistics/activity).</summary>
    public static readonly TimeSpan MaximumActivityPeriod = TimeSpan.FromDays(31);

    /// <summary>Asset size cap in bytes, applied to the upload and to the stored (sanitized) bytes.</summary>
    public const int MaximumAssetBytes = 1_048_576;
    public const int MaximumAssetNameLength = 100;
    /// <summary>Largest accepted width or height in pixels (SVG: user units of the viewBox).</summary>
    public const int MaximumAssetDimension = 16_384;

    public static int SlotCount(DisplayPageLayout layout) => layout switch
    {
        DisplayPageLayout.Single => 1,
        DisplayPageLayout.TwoColumns => 2,
        DisplayPageLayout.ThreeColumns => 3,
        DisplayPageLayout.Grid2x2 => 4,
        _ => 0
    };

    /// <summary>Inclusive row range per panel kind; null when the kind has no rows.</summary>
    public static (int Minimum, int Maximum, int Default)? Rows(DisplayPanelKind kind) => kind switch
    {
        DisplayPanelKind.LatestResults => (5, 40, 20),
        DisplayPanelKind.Leaderboard => (3, 25, 10),
        DisplayPanelKind.LapTotals => (3, 48, 24),
        DisplayPanelKind.Challenge => (3, 48, 10),
        _ => null
    };
}

public static class DisplayContentTypes
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string WebP = "image/webp";
    public const string Svg = "image/svg+xml";

    public static readonly IReadOnlyList<string> All = [Png, Jpeg, WebP, Svg];
}

/// <summary>ProblemDetails extension "code" values.</summary>
public static class DisplayErrorCodes
{
    public const string Invalid = "displays.invalid";
    public const string NotFound = "displays.not_found";
    public const string VersionConflict = "displays.version_conflict";
    public const string AssetInUse = "displays.asset_in_use";
    public const string DependencyUnavailable = "displays.dependency_unavailable";
    /// <summary>The caller lacks <c>displays.manage</c> on the display's facility (or on the platform, for shared images in use elsewhere).</summary>
    public const string Forbidden = "displays.forbidden";
    /// <summary>
    /// Info screens (or Website) is not in effect at the display's facility: 402 Payment Required on public screen
    /// routes, the same code Statistics uses (owner decision 2026-12-01: never 404 for a switched-off facility).
    /// </summary>
    public const string FacilityInactive = "facility.subscription_inactive";
    /// <summary>The viewer has neither an allowed address nor the secret link of the facility: 403 on public screen routes.</summary>
    public const string Restricted = "displays.restricted";
}
