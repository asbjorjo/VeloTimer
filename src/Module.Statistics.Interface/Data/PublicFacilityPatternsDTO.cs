namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// When a published facility's track is usually busy (api/statistics-public-patterns-contract.md): for every local
/// weekday and hour, the riders on track averaged over the whole weeks from <see cref="From"/> to <see cref="To"/>
/// (local midnights, as UTC instants; <see cref="To"/> is this week's local Monday). Every session counts, private
/// profiles and unowned transponders included, as counts only. Hours with fewer than 3 rider-hours in the period, or
/// whose average rounds to 0, are left out; averages are rounded to one decimal.
/// </summary>
public sealed record PublicBusyHoursDTO(
    Guid FacilityId,
    string TimeZone,
    int Weeks,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<PublicBusyHourDTO> Hours);

/// <summary>Average riders on track in one local weekday and hour. <see cref="DayOfWeek"/> is ISO: 1 = Monday, 7 = Sunday.</summary>
public sealed record PublicBusyHourDTO(int DayOfWeek, int Hour, double AverageRiders);

/// <summary>
/// When the air at a published facility is usually thin, so times are fast (api/statistics-public-patterns-contract.md):
/// air density (kg/m³) from Statistics' hourly conditions copy over <see cref="From"/> to <see cref="To"/>, grouped by
/// local weekday and hour and by local month, with the fastest local days. <see cref="ShareBelowRecentMean"/> is the
/// share (0 to 1) of hours whose density was below the facility's mean over the 30 days before that hour (not including it); null when no
/// hour had 24 hours of history before it. <see cref="Estimated"/> is true when any hour rests on typical hall values.
/// <see cref="Attribution"/> is the MET Norway credit (CC BY 4.0) to show with the values; null without values.
/// </summary>
public sealed record PublicConditionsProfileDTO(
    Guid FacilityId,
    string TimeZone,
    DateTimeOffset From,
    DateTimeOffset To,
    string? Environment,
    int Hours,
    bool Estimated,
    double? MeanAirDensity,
    double? LowestAirDensity,
    double? HighestAirDensity,
    double? ShareBelowRecentMean,
    IReadOnlyList<PublicConditionsHourDTO> ByWeekdayHour,
    IReadOnlyList<PublicConditionsMonthDTO> ByMonth,
    IReadOnlyList<PublicConditionsDayDTO> FastestDays,
    PublicConditionsAttributionDTO? Attribution);

/// <summary>Air density (kg/m³) in one local weekday and hour over the period. <see cref="DayOfWeek"/> is ISO: 1 = Monday.</summary>
public sealed record PublicConditionsHourDTO(int DayOfWeek, int Hour, int Hours,
    double MeanAirDensity, double LowestAirDensity, double HighestAirDensity);

/// <summary>Air density (kg/m³) in one local calendar month of the period.</summary>
public sealed record PublicConditionsMonthDTO(int Year, int Month, int Hours,
    double MeanAirDensity, double LowestAirDensity, double HighestAirDensity);

/// <summary>One local day with its mean and lowest air density (kg/m³) over the hours that have a value.</summary>
public sealed record PublicConditionsDayDTO(DateOnly Date, int Hours, double MeanAirDensity, double LowestAirDensity);

/// <summary>A credit line with its links.</summary>
public sealed record PublicConditionsAttributionDTO(string Text, string Url, string LicenseUrl)
{
    /// <summary>MET Norway data is CC BY 4.0 (https://docs.api.met.no/doc/TermsOfService).</summary>
    public static PublicConditionsAttributionDTO MetNorway { get; } =
        new("MET Norway", "https://www.met.no/en", "https://creativecommons.org/licenses/by/4.0/");
}
