using System.Text.Json.Serialization;

namespace VeloTime.Module.Conditions.Interface;

/// <summary>Routes of the Conditions API (api/conditions-contract.md).</summary>
public static class ConditionsRoutes
{
    public const string FacilityCurrent = "/api/conditions/facilities/{facilityId:guid}/current";
    public const string FacilitiesCurrent = "/api/conditions/facilities/current";
    /// <summary>The most facilities one batch read may ask for.</summary>
    public const int MaximumBatch = 200;
    /// <summary>Effective conditions per hour for every facility; Statistics keeps its copy from it (analysis, phase 3).</summary>
    public const string Hours = "/api/conditions/hours";
    /// <summary>The longest range one hours read may cover.</summary>
    public static readonly TimeSpan MaximumHoursRange = TimeSpan.FromDays(31);
}

/// <summary>Where a value came from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConditionsSourceKind>))]
public enum ConditionsSourceKind
{
    /// <summary>MET Norway Locationforecast, the forecast for the current hour.</summary>
    MetForecast,
    /// <summary>Typical hall values a facility admin entered.</summary>
    Typical,
    /// <summary>A sensor at the track, reporting through the facility's timing agent.</summary>
    FacilitySensor,
}

/// <summary>Whether the facility rides indoors; mirrors the Facilities setting.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConditionsEnvironment>))]
public enum ConditionsEnvironment
{
    Indoor,
    Outdoor,
}

/// <summary>
/// The conditions at a facility now (docs/atmospheric-conditions-plan.md, "Effective conditions"). SI units throughout:
/// pascal, kelvin, relative humidity as a fraction, m/s, degrees, kg/m³; times in UTC.
/// </summary>
public sealed class FacilityConditionsDTO
{
    public Guid FacilityId { get; set; }
    public ConditionsEnvironment Environment { get; set; }
    /// <summary>The hour the MET reading describes, or the time of the newest sensor reading used.</summary>
    public DateTimeOffset Time { get; set; }
    /// <summary>When the newest value shown was fetched or measured.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>Pressure at the track; null without a sensor and without an elevation.</summary>
    public double? Pressure { get; set; }
    /// <summary>Where <see cref="Pressure"/> came from: a sensor, or MET brought up to the elevation; null when unknown.</summary>
    public ConditionsSourceKind? PressureSource { get; set; }
    /// <summary>Pressure reduced to sea level, as weather services report it; null without a recent MET reading.</summary>
    public double? PressureSeaLevel { get; set; }
    /// <summary>
    /// The temperature riders meet: a sensor's where riders are, else outdoors the weather's and indoors the hall's
    /// typical value. Null for a hall with neither.
    /// </summary>
    public double? Temperature { get; set; }
    public double? RelativeHumidity { get; set; }
    /// <summary>Where <see cref="Temperature"/> and <see cref="RelativeHumidity"/> came from; null when unknown.</summary>
    public ConditionsSourceKind? TemperatureSource { get; set; }
    /// <summary>The weather outside the facility (MET); null without a recent MET reading.</summary>
    public double? OutsideTemperature { get; set; }
    public double? OutsideRelativeHumidity { get; set; }
    /// <summary>Wind outside, m/s; null when the source has none.</summary>
    public double? WindSpeed { get; set; }
    /// <summary>Where the wind comes from, degrees clockwise from north.</summary>
    public double? WindFromDirection { get; set; }
    /// <summary>Air density at the track; null when pressure, temperature or humidity is unknown.</summary>
    public double? AirDensity { get; set; }
    /// <summary>The density rests on typical hall values rather than a measurement.</summary>
    public bool AirDensityEstimated { get; set; }
    /// <summary>The mean density over the last 30 days, worked out the same way; null with too little history.</summary>
    public double? AirDensityMean { get; set; }
    /// <summary>The credit the MET data's licence asks for, to show wherever it is shown; null when no MET value is.</summary>
    public ConditionsAttributionDTO? Attribution { get; set; } = ConditionsAttributionDTO.MetNorway;
}

/// <summary>A credit line with its links.</summary>
public sealed class ConditionsAttributionDTO
{
    public string Text { get; set; } = "";
    public string Url { get; set; } = "";
    public string LicenseUrl { get; set; } = "";

    /// <summary>MET Norway data is CC BY 4.0 (https://docs.api.met.no/doc/TermsOfService).</summary>
    public static ConditionsAttributionDTO MetNorway => new()
    {
        Text = "MET Norway",
        Url = "https://www.met.no/en",
        LicenseUrl = "https://creativecommons.org/licenses/by/4.0/",
    };
}

/// <summary>
/// The effective conditions at one facility for one hour, as riders met them (docs/atmospheric-conditions-plan.md,
/// "Analysis"). SI units: pascal, kelvin, relative humidity as a fraction, kg/m³; the hour in UTC.
/// </summary>
public sealed class FacilityConditionsHourDTO
{
    public Guid FacilityId { get; set; }
    /// <summary>The start of the hour.</summary>
    public DateTimeOffset Time { get; set; }
    public ConditionsEnvironment Environment { get; set; }
    /// <summary>Pressure at the track; null when the facility has no elevation.</summary>
    public double? Pressure { get; set; }
    /// <summary>The temperature riders met; null for a hall without typical values.</summary>
    public double? Temperature { get; set; }
    public double? RelativeHumidity { get; set; }
    public ConditionsSourceKind? TemperatureSource { get; set; }
    public double? OutsideTemperature { get; set; }
    public double? OutsideRelativeHumidity { get; set; }
    /// <summary>Air density at the track; null when pressure, temperature or humidity is unknown.</summary>
    public double? AirDensity { get; set; }
    public bool AirDensityEstimated { get; set; }
}
