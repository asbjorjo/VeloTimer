namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// The atmospheric conditions during a riding session (docs/atmospheric-conditions-plan.md, "Analysis"): the means over
/// the hours the session touched. SI units: kg/m³, Pa, K, relative humidity as a fraction.
/// </summary>
/// <param name="Environment"><c>Indoor</c> or <c>Outdoor</c>.</param>
/// <param name="Hours">Hours of conditions the means are over.</param>
/// <param name="AirDensity">Mean air density; null when no hour had one (a hall without typical values, no elevation).</param>
/// <param name="AirDensityMin">Lowest hourly density during the session.</param>
/// <param name="AirDensityMax">Highest hourly density during the session.</param>
/// <param name="AirDensityEstimated">The density rests on the hall's typical temperature and humidity.</param>
/// <param name="AirDensityReference">The facility's mean density over the 30 days before the session ended (at least a
/// day of hours); null otherwise.</param>
/// <param name="TemperatureSource"><c>MetForecast</c>, <c>MetObservation</c>, <c>FacilitySensor</c> or <c>Typical</c>: the last hour's with a
/// temperature, but <c>Typical</c> as soon as one hour's is; null when the temperature is unknown.</param>
/// <param name="OutsideTemperature">The weather outside the facility.</param>
public sealed record RiderSessionConditionsDTO(Guid SessionId, Guid FacilityId, string Environment, int Hours,
    double? AirDensity, double? AirDensityMin, double? AirDensityMax, bool AirDensityEstimated, double? AirDensityReference,
    double? Pressure, double? Temperature, double? RelativeHumidity, string? TemperatureSource, double? OutsideTemperature,
    double? OutsideRelativeHumidity);

/// <summary>
/// A rider's results for one statistics item against the air density they were set in (docs/atmospheric-conditions-plan.md,
/// "Analysis"): the best valid result of each of the rider's latest sessions in the range. Results stay raw; the adjusted
/// time is shown only here.
/// </summary>
/// <param name="Sessions">Sessions with a valid result for the item in the range (at most the limit).</param>
/// <param name="SessionsWithoutConditions">Of those, sessions whose result has no air density (left out of the points).</param>
/// <param name="Points">Results with a density, oldest first.</param>
/// <param name="Bands">The best result per density band of <see cref="BandWidth"/>, densest first.</param>
/// <param name="BandWidth">Width of a band in kg/m³.</param>
/// <param name="Reference">The conditions the adjusted times are normalised to.</param>
public sealed record RiderConditionsAnalysisDTO(Guid StatisticsItemId, int Sessions, int SessionsWithoutConditions,
    IReadOnlyList<RiderConditionsPointDTO> Points, IReadOnlyList<RiderConditionsBandDTO> Bands, double BandWidth,
    RiderConditionsReferenceDTO? Reference = null);

/// <summary>
/// The conditions a rider analysis normalises adjusted times to (api/rider-sessions-contract.md, "Conditions").
/// </summary>
/// <param name="Kind"><c>Own</c> (each result's own facility), <c>Facility</c> (one chosen facility) or <c>Custom</c>
/// (values the user gave).</param>
/// <param name="Conditions"><c>Average</c> (the facility's mean over the analysed period) or <c>Current</c> (its latest
/// hour); null for <c>Custom</c>.</param>
/// <param name="FacilityId">The chosen facility; null for <c>Own</c> and <c>Custom</c>.</param>
/// <param name="AirDensity">The reference density, kg/m³, when every point shares one; null when each facility has its own.</param>
/// <param name="Time">Start of the hour the <c>Current</c> conditions are from, when one facility's hour is used.</param>
/// <param name="AverageFallback"><c>Own</c> with <c>Current</c>: some facility had no hour in the last day, so its
/// points use its average.</param>
/// <param name="Elevation">Custom: the elevation given, metres.</param>
/// <param name="Pressure">Custom: the pressure at the track used, Pa (given, or derived from elevation).</param>
/// <param name="Temperature">Custom: the temperature used, K (given, or the standard atmosphere's at the elevation).</param>
/// <param name="RelativeHumidity">Custom: the relative humidity used, a fraction (0 when not given).</param>
/// <param name="Facilities"><c>Own</c> and <c>Facility</c> in the conditions analysis: the conditions used at each
/// facility, the one with the most points first; null otherwise.</param>
public sealed record RiderConditionsReferenceDTO(string Kind, string? Conditions, Guid? FacilityId, double? AirDensity,
    DateTimeOffset? Time, bool AverageFallback, double? Elevation = null, double? Pressure = null, double? Temperature = null,
    double? RelativeHumidity = null, IReadOnlyList<RiderConditionsReferenceFacilityDTO>? Facilities = null);

/// <summary>
/// The conditions at one facility that adjusted times are normalised to. Only the density enters the adjustment; the
/// other values are the conditions it was read with, so they are null when the facility did not have them.
/// </summary>
/// <param name="Conditions"><c>Average</c> or <c>Current</c>; <c>Average</c> also when it stands in for a facility
/// without a recent hour.</param>
/// <param name="AirDensity">The reference density, kg/m³.</param>
/// <param name="AirDensityEstimated">The density rests, at least in part, on the hall's typical temperature and humidity.</param>
/// <param name="Pressure">Pressure at the track, Pa.</param>
/// <param name="Temperature">The temperature riders met, K.</param>
/// <param name="RelativeHumidity">A fraction.</param>
/// <param name="Time">Start of the hour <c>Current</c> conditions are from; null for <c>Average</c>.</param>
public sealed record RiderConditionsReferenceFacilityDTO(Guid FacilityId, string Conditions, double AirDensity,
    bool AirDensityEstimated, double? Pressure, double? Temperature, double? RelativeHumidity, DateTimeOffset? Time);

/// <summary>
/// One session's best result for the item with the conditions in the hour it ended.
/// </summary>
/// <param name="ReferenceAirDensity">The density the adjusted time is normalised to (see
/// <see cref="RiderConditionsAnalysisDTO.Reference"/>); by default the mean density of the result's own facility over the
/// analysed period.</param>
/// <param name="AdjustedDuration">The time at the reference density, <c>t · (ρ_ref / ρ)^(1/3)</c>: assumes steady effort
/// and speed set by air drag, so it is an estimate.</param>
public sealed record RiderConditionsPointDTO(Guid SessionId, Guid EntryId, Guid FacilityId, DateTimeOffset TimeEnd,
    TimeSpan Duration, double Speed, double AirDensity, bool AirDensityEstimated, double? Pressure, double? Temperature,
    double ReferenceAirDensity, TimeSpan AdjustedDuration);

/// <summary>The best result among the points whose density is in [<see cref="AirDensityFrom"/>, <see cref="AirDensityTo"/>).</summary>
public sealed record RiderConditionsBandDTO(double AirDensityFrom, double AirDensityTo, int Count, TimeSpan BestDuration,
    Guid BestSessionId);
