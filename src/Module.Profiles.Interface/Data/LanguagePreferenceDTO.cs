namespace VeloTime.Module.Profiles.Interface.Data;

/// <summary>A user's saved language preference; null means that no preference is saved.</summary>
public sealed record LanguagePreferenceDTO(string? Language);

/// <summary>Sets the authenticated user's language preference to a canonical supported value.</summary>
public sealed record UpdateLanguagePreferenceRequest(string? Language);

/// <summary>A complete display-preference snapshot. Unit values are explicit stable wire codes.</summary>
/// <remarks>Browser and UTC modes use a null time-zone ID; timeZone mode requires a valid IANA ID.</remarks>
/// <param name="TimeZoneId">An IANA identifier only when time mode is <c>timeZone</c>; otherwise null.</param>
/// <param name="DateTimeCulture">
/// Presentation-only date/time formatting override, independent of time mode and time zone.
/// Null follows the resolved UI language; <c>browser</c> explicitly uses the browser locale;
/// <c>en</c> and <c>nb-NO</c> explicitly select a supported formatting culture.
/// </param>
/// <param name="ThemeMode">
/// Saved light/dark override: <c>system</c>, <c>light</c> or <c>dark</c>. Null means the account has never
/// chosen one, so the browser keeps its own choice. Not part of <see cref="UpdateDisplayPreferenceRequest"/>;
/// set it with <see cref="UpdateThemePreferenceRequest"/>.
/// </param>
public sealed record DisplayPreferenceDTO(
    string DistanceUnit, string SpeedUnit, string TimeMode, string? TimeZoneId, string? DateTimeCulture = null,
    string? ThemeMode = null);

/// <summary>Replaces all display preferences as one complete snapshot.</summary>
/// <remarks>Browser and UTC modes require a null time-zone ID; timeZone mode requires a valid IANA ID.</remarks>
/// <param name="TimeZoneId">An IANA identifier only when time mode is <c>timeZone</c>; otherwise null.</param>
/// <param name="DateTimeCulture">
/// Presentation-only date/time formatting override, independent of time mode and time zone.
/// Null or omission follows the resolved UI language; <c>browser</c> explicitly uses the browser locale;
/// <c>en</c> and <c>nb-NO</c> explicitly select a supported formatting culture.
/// </param>
public sealed record UpdateDisplayPreferenceRequest(
    string DistanceUnit, string SpeedUnit, string TimeMode, string? TimeZoneId, string? DateTimeCulture = null);

/// <summary>Sets only the saved theme mode; the other display preferences are left as they are.</summary>
/// <param name="ThemeMode">Exactly <c>system</c>, <c>light</c> or <c>dark</c>.</param>
public sealed record UpdateThemePreferenceRequest(string? ThemeMode);

/// <summary>A supported named time zone and its human-readable search/display label.</summary>
public sealed record TimeZoneOptionDTO(string Id, string DisplayName);
