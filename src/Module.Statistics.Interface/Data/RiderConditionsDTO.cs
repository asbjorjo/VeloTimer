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
/// <param name="TemperatureSource"><c>MetForecast</c>, <c>MetObservation</c>, <c>FacilitySensor</c> or <c>Typical</c>; null when the temperature is unknown.</param>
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
public sealed record RiderConditionsAnalysisDTO(Guid StatisticsItemId, int Sessions, int SessionsWithoutConditions,
    IReadOnlyList<RiderConditionsPointDTO> Points, IReadOnlyList<RiderConditionsBandDTO> Bands, double BandWidth);

/// <summary>
/// One session's best result for the item with the conditions in the hour it ended.
/// </summary>
/// <param name="ReferenceAirDensity">The facility's mean density over the range (the hours of the analysed period at that
/// facility).</param>
/// <param name="AdjustedDuration">The time at the reference density, <c>t · (ρ_ref / ρ)^(1/3)</c>: assumes steady effort
/// and speed set by air drag, so it is an estimate.</param>
public sealed record RiderConditionsPointDTO(Guid SessionId, Guid EntryId, Guid FacilityId, DateTimeOffset TimeEnd,
    TimeSpan Duration, double Speed, double AirDensity, bool AirDensityEstimated, double? Pressure, double? Temperature,
    double ReferenceAirDensity, TimeSpan AdjustedDuration);

/// <summary>The best result among the points whose density is in [<see cref="AirDensityFrom"/>, <see cref="AirDensityTo"/>).</summary>
public sealed record RiderConditionsBandDTO(double AirDensityFrom, double AirDensityTo, int Count, TimeSpan BestDuration,
    Guid BestSessionId);
