namespace VeloTime.Module.Profiles.Interface;

public static class ProfilePreferenceRoutes
{
    public const string CurrentLanguage = "/api/profiles/me/preferences";
    public const string UpdateLanguage = "/api/profiles/me/preferences/language";
    public const string CurrentDisplayPreference = "/api/profiles/me/preferences/display";
    public const string UpdateDisplayPreference = "/api/profiles/me/preferences/display";
    public const string SupportedTimeZoneCatalogue = "/api/profiles/me/preferences/time-zones";
    public const string HomeFacility = "/api/profiles/me/preferences/home-facility";
    public const string AdminFacility = "/api/profiles/me/preferences/admin-facility";
    public const string UpdateThemeMode = "/api/profiles/me/preferences/display/theme";
}

public static class ProfileLanguageCodes
{
    public const string English = "en";
    public const string NorwegianBokmal = "nb-NO";

    public static bool IsSupportedPreference(string? language) =>
        language is English or NorwegianBokmal;
}

public static class ProfileDisplayPreferenceCodes
{
    public const string Metres = "m";
    public const string DefaultDistanceUnit = Metres;
    public const string Feet = "ft";

    public const string KilometresPerHour = "km/h";
    public const string DefaultSpeedUnit = KilometresPerHour;
    public const string MilesPerHour = "mph";
    public const string MetresPerSecond = "m/s";

    public const string BrowserTime = "browser";
    public const string DefaultTimeMode = BrowserTime;
    public const string UtcTime = "utc";
    public const string NamedTimeZone = "timeZone";
}

/// <summary>Presentation-only date/time formatting cultures, independent of time-zone selection.</summary>
public static class ProfileDateTimeCultureCodes
{
    public const string Browser = "browser";
    public const string English = ProfileLanguageCodes.English;
    public const string NorwegianBokmal = ProfileLanguageCodes.NorwegianBokmal;

    /// <summary>Null follows the resolved UI language; non-null codes must match exactly.</summary>
    public static bool IsSupportedPreference(string? culture) =>
        culture is null or Browser or English or NorwegianBokmal;
}

/// <summary>12- or 24-hour clock for shown times, independent of the date/time culture and UI language.</summary>
public static class ProfileHourCycleCodes
{
    /// <summary>12-hour clock with AM/PM.</summary>
    public const string TwelveHour = "h12";
    /// <summary>24-hour clock (00-23).</summary>
    public const string TwentyFourHour = "h23";

    /// <summary>Null follows the date/time culture; non-null codes must match exactly.</summary>
    public static bool IsSupportedPreference(string? hourCycle) =>
        hourCycle is null or TwelveHour or TwentyFourHour;
}

/// <summary>
/// Numeric date format for shown dates, independent of the date/time culture and UI language. Each code is the
/// pattern it shows: year-month-day, day.month.year, day/month/year or month/day/year, with two-digit day and month.
/// </summary>
public static class ProfileDateFormatCodes
{
    public const string Iso = "yyyy-MM-dd";
    public const string DayMonthYearDots = "dd.MM.yyyy";
    public const string DayMonthYearSlashes = "dd/MM/yyyy";
    public const string MonthDayYearSlashes = "MM/dd/yyyy";

    /// <summary>Null follows the date/time culture; non-null codes must match exactly.</summary>
    public static bool IsSupportedPreference(string? dateFormat) =>
        dateFormat is null or Iso or DayMonthYearDots or DayMonthYearSlashes or MonthDayYearSlashes;
}

/// <summary>Light/dark theme override. Null (never chosen) keeps whatever the browser already uses.</summary>
public static class ProfileThemeModeCodes
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    public static bool IsSupportedMode(string? mode) => mode is System or Light or Dark;

    /// <summary>Null means the account has no saved theme; otherwise one of the three modes.</summary>
    public static bool IsSupportedPreference(string? mode) => mode is null || IsSupportedMode(mode);
}

public static class ProfilePreferenceErrorCodes
{
    public const string InvalidLanguage = "profiles.invalid_language";
    public const string InvalidIdentity = "profiles.invalid_identity";
    public const string InvalidDistanceUnit = "profiles.invalid_distance_unit";
    public const string InvalidSpeedUnit = "profiles.invalid_speed_unit";
    public const string InvalidTimeMode = "profiles.invalid_time_mode";
    public const string InvalidTimeZone = "profiles.invalid_time_zone";
    public const string InvalidDateTimeCulture = "profiles.invalid_date_time_culture";
    public const string TimeZoneRequired = "profiles.time_zone_required";
    public const string TimeZoneNotAllowed = "profiles.time_zone_not_allowed";
    public const string InvalidFacility = "profiles.invalid_facility";
    public const string InvalidThemeMode = "profiles.invalid_theme_mode";
    public const string InvalidHourCycle = "profiles.invalid_hour_cycle";
    public const string InvalidDateFormat = "profiles.invalid_date_format";
}
