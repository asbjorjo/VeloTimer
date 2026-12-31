using Microsoft.Extensions.Localization;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Conditions;

/// <summary>
/// The conditions line of a Strava description (api/export-contract.md "Conditions"). It matches the line Export writes
/// itself (Module.Export ExportActivityText): what is known of the air riders met, marked when it rests on the hall's
/// typical values, and the credit MET Norway's licence asks for. Null when nothing is known.
/// </summary>
public static class ExportConditionsLine
{
    public static string? Format(RiderSessionConditionsDTO? conditions, IStringLocalizer localizer, IFormatProvider culture)
    {
        if (conditions is null) return null;
        var parts = new List<string>();
        if (conditions.Temperature is { } temperature)
        {
            var value = ConditionsFormat.Temperature(temperature, culture);
            parts.Add(conditions.TemperatureSource == "Typical" ? localizer["ExportConditionsTypicalTemperature", value] : $"{value} °C");
            // Indoors an unmeasured humidity is assumed, which shows only as an estimated density (or none to tell by).
            if (conditions.RelativeHumidity is { } humidity 
                && conditions is { Environment: "Outdoor" } or { AirDensity: not null, AirDensityEstimated: false })
                parts.Add(localizer["ExportConditionsHumidity", ConditionsFormat.Humidity(humidity, culture)]);
        }
        if (conditions.Pressure is { } pressure) parts.Add($"{ConditionsFormat.Pressure(pressure, culture)} hPa");
        if (conditions.AirDensity is { } density)
            parts.Add(localizer[conditions.AirDensityEstimated ? "ExportConditionsDensityEstimated" : "ExportConditionsDensity",
                ConditionsFormat.Density(density, culture)]);
        return parts.Count == 0 ? null : localizer["ExportConditions", string.Join(", ", parts)];
    }
}
