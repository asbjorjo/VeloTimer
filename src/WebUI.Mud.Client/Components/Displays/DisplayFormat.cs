using System.Globalization;
using System.Resources;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.Components.Displays;

/// <summary>
/// Presentation of one display's content: strings in the display's language (not the viewer's UI culture, so the
/// admin preview shows what the screen shows), numbers in that language's culture, and times in the display's time
/// zone. Converts the SI values of <see cref="DisplayContentDTO"/>: m/s to km/h; distances follow the WebUI rule
/// (<see cref="DistanceFormat"/>: metres up to 10 km, then km, without decimals over 100 km).
/// </summary>
public sealed class DisplayFormat
{
    private static readonly ResourceManager Resources =
        new("VeloTime.WebUI.Mud.Client.Resources.SharedResource", typeof(SharedResource).Assembly);

    private DisplayFormat(DisplayLanguage language, TimeZoneInfo timeZone, VeloTime.Module.Facilities.Interface.Sports.SportType sport)
    {
        Sport = sport;
        LanguageTag = language == DisplayLanguage.NorwegianBokmal ? "nb-NO" : "en";
        Culture = CultureInfo.GetCultureInfo(LanguageTag);
        TimeZone = timeZone;
    }

    /// <summary>BCP 47 tag of the display language: <c>en</c> or <c>nb-NO</c>.</summary>
    public string LanguageTag { get; }
    public CultureInfo Culture { get; }
    /// <summary>The display's IANA zone; UTC when the host does not know it.</summary>
    public TimeZoneInfo TimeZone { get; }
    /// <summary>The facility's sport; the participant words follow it.</summary>
    public VeloTime.Module.Facilities.Interface.Sports.SportType Sport { get; }

    public static DisplayFormat For(DisplayContentDTO content) => For(content.Language, content.TimeZone, content.Facility?.Sport);

    public static DisplayFormat For(DisplayLanguage language, string? timeZone, string? sport = null) =>
        new(language, Zone(timeZone), SportWords.Parse(sport));

    /// <summary>"Rider" (or the sport's word) in the display language.</summary>
    public string Participant => this[SportWords.ParticipantKey(Sport)];

    /// <summary>"Riders" (or the sport's word) in the display language.</summary>
    public string Participants => this[SportWords.ParticipantsKey(Sport)];

    private static TimeZoneInfo Zone(string? id) =>
        !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;

    /// <summary>The localized string in the display language, or the key when missing.</summary>
    public string this[string key] => Resources.GetString(key, Culture) ?? key;

    public string Text(string key, params object?[] arguments) => string.Format(Culture, this[key], arguments);

    public DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, TimeZone);

    /// <summary>Wall clock in the display zone, 24-hour, as shown in the header.</summary>
    public string Clock(DateTimeOffset instant) => Local(instant).ToString("HH:mm", CultureInfo.InvariantCulture);

    public string ClockWithSeconds(DateTimeOffset instant) => Local(instant).ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string Duration(TimeSpan duration) => TimeFormat.Duration(duration, Culture);

    public static double KilometresPerHour(double metresPerSecond) => metresPerSecond * 3.6;

    public string Speed(double metresPerSecond) => KilometresPerHour(metresPerSecond).ToString("N1", Culture);

    public string SpeedUnit => this["ScreenSpeedUnit"];

    /// <summary>A distance as value and unit by the shared WebUI rule (<see cref="DistanceFormat"/>); screens are metric.</summary>
    public (string Value, string Unit) DistanceParts(double metres) => DistanceFormat.Parts(metres, feet: false, Culture, "N0");

    public string Distance(double metres) => DistanceParts(metres) is var (value, unit) ? $"{value} {unit}" : "";

    /// <summary>The name in the display language.</summary>
    public string Name(string english, string norwegian) => LanguageTag == "nb-NO" ? norwegian : english;

    public string Count(long value) => value.ToString("N0", Culture);

    /// <summary>Localized period name, e.g. "Today", "Season 2026–2027", "Last 7 days", "1 Dec 2025 – 31 Dec 2025".</summary>
    public string Period(DisplayResolvedPeriodDTO? period)
    {
        if (period is null) return "";
        return period.Kind switch
        {
            DisplayPeriodKind.Today => this["ScreenPeriodToday"],
            DisplayPeriodKind.ThisWeek => this["ScreenPeriodThisWeek"],
            DisplayPeriodKind.ThisMonth => this["ScreenPeriodThisMonth"],
            DisplayPeriodKind.Season => Text("ScreenPeriodSeason", Season(period)),
            DisplayPeriodKind.PreviousSeason => Text("ScreenPeriodPreviousSeason", Season(period)),
            DisplayPeriodKind.AllTime => this["ScreenPeriodAllTime"],
            DisplayPeriodKind.LastNDays => period.Days == 1 ? this["ScreenPeriodToday"] : Text("ScreenPeriodLastNDays", period.Days ?? 0),
            DisplayPeriodKind.FixedWindow => Text("ScreenPeriodFixedWindow", Start(period.FromUtc), End(period.ToUtc)),
            _ => ""
        };
    }

    private static string Season(DisplayResolvedPeriodDTO period) => (period.SeasonStartYear, period.SeasonEndYear) switch
    {
        ({ } start, { } end) when start != end => FormattableString.Invariant($"{start}–{end}"),
        ({ } start, _) => start.ToString(CultureInfo.InvariantCulture),
        _ => ""
    };

    private string Date(DateTimeOffset? instant) => instant is { } value
        ? Local(value).ToString(LanguageTag == "nb-NO" ? "d. MMM yyyy" : "d MMM yyyy", Culture)
        : "";

    // A custom period shows whole days as dates ("24 Dec 2026 – 31 Dec 2026", end day included) and adds the 24-hour
    // wall clock to a bound that is not a local midnight ("24 Dec 2026 18:00 – 26 Dec 2026 12:00", end exclusive).
    public string Start(DateTimeOffset? from) => from is { } value && !IsMidnight(value)
        ? $"{Date(value)} {Clock(value)}"
        : Date(from);

    private string End(DateTimeOffset? to) => to is { } value && !IsMidnight(value)
        ? $"{Date(value)} {Clock(value)}"
        : Date(to?.AddTicks(-1));

    private bool IsMidnight(DateTimeOffset instant) => Local(instant).TimeOfDay == TimeSpan.Zero;

    /// <summary>The muted message for a panel that has no data to show.</summary>
    public string Status(DisplayPanelStatus status, DisplayPanelStatusReason? reason) => (status, reason) switch
    {
        (DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ItemNotAtFacility) => this["ScreenPanelItemNotAtFacility"],
        (DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoDefaultLapItem) => this["ScreenPanelNoDefaultLapItem"],
        (DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.PeriodTooLong) => this["ScreenPanelPeriodTooLong"],
        (DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoConditions) => this["ScreenPanelNoConditions"],
        (DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.NoTrackOutline) => this["ScreenPanelNoTrackOutline"],
        (DisplayPanelStatus.NotConfigured, DisplayPanelStatusReason.ChallengeNotAvailable) => this["ScreenPanelChallengeNotAvailable"],
        (DisplayPanelStatus.NotConfigured, _) => this["ScreenPanelNotConfigured"],
        _ => this["ScreenPanelUnavailable"]
    };

    public static string Code<T>(T value) where T : struct, Enum
    {
        try { return DisplayEnumConverter<T>.Code(value).ToLowerInvariant(); }
        catch (System.Text.Json.JsonException) { return "unknown"; }
    }
}
