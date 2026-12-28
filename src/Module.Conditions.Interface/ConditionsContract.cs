using System.Text.Json.Serialization;

namespace VeloTime.Module.Conditions.Interface;

/// <summary>Routes of the Conditions API (api/conditions-contract.md).</summary>
public static class ConditionsRoutes
{
    public const string FacilityCurrent = "/api/conditions/facilities/{facilityId:guid}/current";
    public const string FacilitiesCurrent = "/api/conditions/facilities/current";
    /// <summary>MET's forecast for the hours ahead, worked out as the conditions now are (MCP phase 4).</summary>
    public const string FacilityForecast = "/api/conditions/facilities/{facilityId:guid}/forecast";
    /// <summary>How far ahead the forecast is stored and served.</summary>
    public static readonly TimeSpan ForecastHorizon = TimeSpan.FromHours(48);
    public const string AdminFacility = "/api/conditions/admin/facilities/{facilityId:guid}";
    public const string AdminFacilityHistory = "/api/conditions/admin/facilities/{facilityId:guid}/history";
    /// <summary>Starts (or restarts) fetching MET Norway observations from Frost for a facility from a date.</summary>
    public const string AdminFacilityObservations = "/api/conditions/admin/facilities/{facilityId:guid}/observations";
    /// <summary>The earliest date an observation backfill may start from, counted back from now.</summary>
    public static readonly TimeSpan MaximumBackfill = TimeSpan.FromDays(366 * 20);
    /// <summary>The most facilities one batch read may ask for.</summary>
    public const int MaximumBatch = 200;
    /// <summary>Effective conditions per hour for every facility; Statistics keeps its copy from it (analysis, phase 3).</summary>
    public const string Hours = "/api/conditions/hours";
    /// <summary>The longest range one hours read may cover.</summary>
    public static readonly TimeSpan MaximumHoursRange = TimeSpan.FromDays(31);
    /// <summary>The longest range of hourly history one read returns.</summary>
    public static readonly TimeSpan MaximumHourRange = TimeSpan.FromDays(93);
    /// <summary>The longest range of daily history one read returns.</summary>
    public static readonly TimeSpan MaximumDayRange = TimeSpan.FromDays(731);
}

/// <summary>How history is summed: one point per hour, or per day in the facility's time zone.</summary>
public enum ConditionsBucket
{
    Hour,
    Day,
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
    /// <summary>
    /// MET Norway observations from the nearest weather station with air pressure, read from Frost. Measured, so it wins
    /// over <see cref="MetForecast"/> for every hour it covers.
    /// </summary>
    MetObservation,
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
/// Conditions at a facility over time (api/conditions-contract.md, "History"): the stored hours, worked out the same way
/// as the conditions now. Day points are the means of that day's hours in the facility's time zone.
/// </summary>
public sealed class FacilityConditionsHistoryDTO
{
    public Guid FacilityId { get; set; }
    public ConditionsEnvironment Environment { get; set; }
    /// <summary><c>hour</c> or <c>day</c>.</summary>
    public string Bucket { get; set; } = "hour";
    /// <summary>The facility's IANA time zone; day points start at its midnight.</summary>
    public string TimeZone { get; set; } = "UTC";
    public DateTimeOffset From { get; set; }
    public DateTimeOffset To { get; set; }
    /// <summary>At least one density rests on typical hall values rather than a measurement.</summary>
    public bool AirDensityEstimated { get; set; }
    /// <summary>Oldest first; hours or days without a stored reading are left out.</summary>
    public List<ConditionsPointDTO> Points { get; set; } = [];
    public ConditionsAttributionDTO Attribution { get; set; } = ConditionsAttributionDTO.MetNorway;
}

/// <summary>One hour or day of conditions; the same units and meanings as <see cref="FacilityConditionsDTO"/>.</summary>
public sealed class ConditionsPointDTO
{
    /// <summary>The start of the hour or day, UTC.</summary>
    public DateTimeOffset Time { get; set; }
    /// <summary>Hours of readings in the point (1 for an hour point).</summary>
    public int Hours { get; set; }
    public double? Pressure { get; set; }
    public double? PressureSeaLevel { get; set; }
    public double? Temperature { get; set; }
    public double? OutsideTemperature { get; set; }
    public double? OutsideRelativeHumidity { get; set; }
    public double? WindSpeed { get; set; }
    public double? AirDensity { get; set; }
    /// <summary>Hours in the point taken from station observations; the rest are forecasts.</summary>
    public int ObservedHours { get; set; }
    /// <summary>Hours in the point whose temperature or pressure a sensor at the track measured.</summary>
    public int SensorHours { get; set; }
}

/// <summary>What a facility admin sees about the facility's conditions: its settings and every source's state.</summary>
public sealed class FacilityConditionsStatusDTO
{
    public Guid FacilityId { get; set; }
    /// <summary>The facility shows conditions (the switch on the facility form).</summary>
    public bool Enabled { get; set; }
    /// <summary>The facility has a map pin; nothing is fetched without one.</summary>
    public bool HasLocation { get; set; }
    public double? Elevation { get; set; }
    public ConditionsEnvironment Environment { get; set; }
    public double? IndoorTemperature { get; set; }
    public double? IndoorRelativeHumidity { get; set; }
    public List<ConditionsSourceStatusDTO> Sources { get; set; } = [];
    /// <summary>Observations can be fetched: Frost is configured on the server and the facility has a pin.</summary>
    public bool ObservationsAvailable { get; set; }
}

/// <summary>Starts fetching station observations for a facility from <see cref="From"/> up to now, then keeps following.</summary>
public sealed class ObservationBackfillRequest
{
    public DateTimeOffset From { get; set; }
}

/// <summary>One source of readings for a facility and how its fetching goes.</summary>
public sealed class ConditionsSourceStatusDTO
{
    public Guid Id { get; set; }
    public ConditionsSourceKind Kind { get; set; }
    public DateTimeOffset? LastFetchedAt { get; set; }
    public DateTimeOffset NextFetchAt { get; set; }
    /// <summary>The last failure, cleared by the next success.</summary>
    public string? LastError { get; set; }
    /// <summary>Stored hours up to now (hours ahead are not counted).</summary>
    public int Readings { get; set; }
    public DateTimeOffset? FirstReading { get; set; }
    public DateTimeOffset? LastReading { get; set; }
    /// <summary>The weather station's id (for example SN18700), for observations.</summary>
    public string? Station { get; set; }
    public string? StationName { get; set; }
    /// <summary>The station's distance from the facility's pin, in metres.</summary>
    public double? StationDistance { get; set; }
    /// <summary>The station's elevation above sea level, in metres.</summary>
    public double? StationElevation { get; set; }
    /// <summary>Observations are fetched up to this time; the next fetch starts here.</summary>
    public DateTimeOffset? FetchedUntil { get; set; }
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

/// <summary>
/// MET's forecast for a facility's hours ahead (api/conditions-contract.md, "Forecast"), each hour worked out as the
/// conditions now are but from MET and the facility's settings alone: outdoors MET's temperature and humidity, indoors
/// the hall's typical values (or, without them, the latest indoor sensor reading held steady, marked estimated), and
/// MET's sea-level pressure brought up to the facility's elevation. <see cref="AirDensityMean"/> is the 30-day mean of
/// the conditions now, to compare against. SI units; times are the UTC hour starts.
/// </summary>
public sealed class FacilityConditionsForecastDTO
{
    public Guid FacilityId { get; set; }
    public ConditionsEnvironment Environment { get; set; }
    /// <summary>When MET's forecast was last fetched or confirmed.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>The mean density over the last 30 days; null with too little history.</summary>
    public double? AirDensityMean { get; set; }
    /// <summary>The hours after the current one, oldest first, up to <see cref="ConditionsRoutes.ForecastHorizon"/>.</summary>
    public List<FacilityConditionsForecastHourDTO> Hours { get; set; } = [];
    public ConditionsAttributionDTO Attribution { get; set; } = ConditionsAttributionDTO.MetNorway;
}

/// <summary>One forecast hour at a facility. SI units: pascal, kelvin, relative humidity as a fraction, m/s, kg/m³.</summary>
public sealed class FacilityConditionsForecastHourDTO
{
    /// <summary>The start of the hour.</summary>
    public DateTimeOffset Time { get; set; }
    /// <summary>Pressure at the track; null when the facility has no elevation.</summary>
    public double? Pressure { get; set; }
    /// <summary>The temperature riders would meet; null for a hall without typical values or an indoor sensor.</summary>
    public double? Temperature { get; set; }
    public double? RelativeHumidity { get; set; }
    public ConditionsSourceKind? TemperatureSource { get; set; }
    public double? OutsideTemperature { get; set; }
    public double? OutsideRelativeHumidity { get; set; }
    public double? WindSpeed { get; set; }
    public double? WindFromDirection { get; set; }
    /// <summary>Air density at the track; null when pressure, temperature or humidity is unknown.</summary>
    public double? AirDensity { get; set; }
    /// <summary>The density rests on typical or held hall values rather than a forecast of them.</summary>
    public bool AirDensityEstimated { get; set; }
}
