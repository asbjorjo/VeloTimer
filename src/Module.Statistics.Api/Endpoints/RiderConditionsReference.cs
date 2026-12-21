using Microsoft.AspNetCore.Mvc;
using Density = VeloTime.Module.Conditions.Interface.AirDensity;

namespace VeloTime.Module.Statistics.Api.Endpoints;

/// <summary>
/// The conditions a rider analysis normalises its adjusted times to (api/rider-sessions-contract.md, "Conditions"):
/// each result's own facility (the default) or one chosen facility, with that facility's average or current conditions,
/// or custom values. Custom values come in these combinations, with an optional relative humidity (dry when left out):
/// <list type="bullet">
/// <item>an air density;</item>
/// <item>a pressure at the track and a temperature;</item>
/// <item>a sea-level pressure (as weather reports give it), an elevation and a temperature;</item>
/// <item>an elevation, with or without a temperature (the standard atmosphere's pressure at that elevation, and its
/// temperature when none is given).</item>
/// </list>
/// SI units: kg/m³, Pa, K, metres, relative humidity as a fraction.
/// </summary>
public sealed class RiderConditionsReferenceQuery
{
    public const string Average = "Average";
    public const string Current = "Current";

    /// <summary>The facility to normalise to; left out, each result's own facility.</summary>
    [FromQuery(Name = "referenceFacilityId")] public Guid? FacilityId { get; init; }
    /// <summary><c>Average</c> (default) or <c>Current</c>.</summary>
    [FromQuery(Name = "referenceConditions")] public string? Conditions { get; init; }
    /// <summary>Custom: air density, kg/m³ (0.5-1.6), on its own.</summary>
    [FromQuery(Name = "referenceAirDensity")] public double? AirDensity { get; init; }
    /// <summary>Custom: elevation, metres (−500 to 5000).</summary>
    [FromQuery(Name = "referenceElevation")] public double? Elevation { get; init; }
    /// <summary>Custom: pressure at the track, Pa (40000-110000), with a temperature.</summary>
    [FromQuery(Name = "referencePressure")] public double? Pressure { get; init; }
    /// <summary>Custom: pressure reduced to sea level, Pa (87000-110000), with an elevation and a temperature.</summary>
    [FromQuery(Name = "referenceSeaLevelPressure")] public double? SeaLevelPressure { get; init; }
    /// <summary>Custom: air temperature, K (223.15-333.15, −50 to 60 °C).</summary>
    [FromQuery(Name = "referenceTemperature")] public double? Temperature { get; init; }
    /// <summary>Custom: relative humidity, a fraction 0-1; left out, dry air.</summary>
    [FromQuery(Name = "referenceHumidity")] public double? RelativeHumidity { get; init; }

    internal bool IsCustom => AirDensity is not null || Elevation is not null || Pressure is not null || SeaLevelPressure is not null
        || Temperature is not null || RelativeHumidity is not null;

    internal bool IsCurrent => string.Equals(Conditions, Current, StringComparison.OrdinalIgnoreCase);

    internal const string Combinations = "Give a reference facility and/or referenceConditions (Average or Current), or custom "
        + "values: referenceAirDensity alone; referencePressure with referenceTemperature; referenceSeaLevelPressure with "
        + "referenceElevation and referenceTemperature; or referenceElevation with an optional referenceTemperature. "
        + "referenceHumidity (0-1) may go with any but referenceAirDensity.";

    /// <summary>The custom reference, or an error; null reference and null error when no custom value was given.</summary>
    internal (CustomReference? Reference, string? Error) Validate()
    {
        if (Conditions is not null && !string.Equals(Conditions, Average, StringComparison.OrdinalIgnoreCase) && !IsCurrent)
            return (null, "Use referenceConditions Average or Current.");
        if (!IsCustom) return (null, null);
        if (FacilityId is not null || Conditions is not null) return (null, Combinations);
        if (Outside(AirDensity, MinimumDensity, MaximumDensity) || Outside(Elevation, -500, 5000) || Outside(Pressure, 40_000, 110_000)
            || Outside(SeaLevelPressure, 87_000, 110_000) || Outside(Temperature, 223.15, 333.15) || Outside(RelativeHumidity, 0, 1))
            return (null, "A custom value is out of range: air density 0.5-1.6 kg/m³, elevation -500-5000 m, pressure "
                + "40000-110000 Pa, sea-level pressure 87000-110000 Pa, temperature 223.15-333.15 K, humidity 0-1.");

        var (reference, error) = Combine();
        // A derived density must be as plausible as a typed one.
        return reference is { AirDensity: < MinimumDensity or > MaximumDensity }
            ? (null, $"The values give an air density of {reference.AirDensity:0.###} kg/m³, outside {MinimumDensity}-{MaximumDensity}.")
            : (reference, error);
    }

    internal const double MinimumDensity = 0.5;
    internal const double MaximumDensity = 1.6;

    private (CustomReference? Reference, string? Error) Combine()
    {
        var humidity = RelativeHumidity ?? 0;
        switch (this)
        {
            case { AirDensity: { } density, Elevation: null, Pressure: null, SeaLevelPressure: null, Temperature: null, RelativeHumidity: null }:
                return (new CustomReference(density, null, null, null, null), null);
            case { Pressure: { } pressure, Temperature: { } temperature, AirDensity: null, Elevation: null, SeaLevelPressure: null }:
                return (Of(null, pressure, temperature, humidity), null);
            case { SeaLevelPressure: { } seaLevel, Elevation: { } elevation, Temperature: { } temperature, AirDensity: null, Pressure: null }:
                return (Of(elevation, AirDensityStation(seaLevel, elevation, temperature), temperature, humidity), null);
            case { Elevation: { } elevation, AirDensity: null, Pressure: null, SeaLevelPressure: null }:
                return (Of(elevation, Density.StandardPressure(elevation),
                    Temperature ?? Density.StandardTemperature(elevation), humidity), null);
            default:
                return (null, Combinations);
        }
    }

    private static double AirDensityStation(double seaLevel, double elevation, double temperature) =>
        Density.StationPressure(seaLevel, elevation, temperature);

    private static CustomReference Of(double? elevation, double pressure, double temperature, double humidity) =>
        new(Density.Of(pressure, temperature, humidity), elevation, pressure, temperature, humidity);

    /// <summary>Out of range, with a little slack so a value converted from display units (−50 °C) is not rejected.</summary>
    private static bool Outside(double? value, double min, double max) =>
        value is { } v && (!double.IsFinite(v) || v < min - 1e-6 || v > max + 1e-6);
}

/// <summary>A custom reference: its density and the values it came from (null when the density was given).</summary>
internal sealed record CustomReference(double AirDensity, double? Elevation, double? Pressure, double? Temperature, double? RelativeHumidity);
