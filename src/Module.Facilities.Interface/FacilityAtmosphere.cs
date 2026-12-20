using System.Text.Json.Serialization;

namespace VeloTime.Module.Facilities.Interface;

/// <summary>
/// Whether a facility rides indoors (docs/atmospheric-conditions-plan.md). Indoors, the weather's pressure applies but its
/// temperature and humidity do not: the hall sets those.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FacilityEnvironment>))]
public enum FacilityEnvironment
{
    Indoor,
    Outdoor,
}

/// <summary>
/// The facility settings atmospheric conditions need (docs/atmospheric-conditions-plan.md), in SI units: elevation in
/// metres above sea level, temperature in kelvin, relative humidity as a fraction (0 to 1).
/// </summary>
public static class FacilityAtmosphere
{
    public const double MinimumElevation = -500;
    public const double MaximumElevation = 9000;
    /// <summary>−20 °C.</summary>
    public const double MinimumIndoorTemperature = 253.15;
    /// <summary>50 °C.</summary>
    public const double MaximumIndoorTemperature = 323.15;

    public static bool IsValidElevation(double? metres) =>
        metres is null || double.IsFinite(metres.Value) && metres.Value is >= MinimumElevation and <= MaximumElevation;

    public static bool IsValidIndoorTemperature(double? kelvin) =>
        kelvin is null || double.IsFinite(kelvin.Value) && kelvin.Value is >= MinimumIndoorTemperature and <= MaximumIndoorTemperature;

    public static bool IsValidRelativeHumidity(double? fraction) =>
        fraction is null || double.IsFinite(fraction.Value) && fraction.Value is >= 0 and <= 1;
}
