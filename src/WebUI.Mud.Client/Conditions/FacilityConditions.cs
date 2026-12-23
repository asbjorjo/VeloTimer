using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Conditions.Interface;

namespace VeloTime.WebUI.Mud.Client.Conditions;

/// <summary>Current atmospheric conditions at facilities (docs/atmospheric-conditions-plan.md, phase 1).</summary>
public interface IFacilityConditionsService
{
    /// <summary>The conditions now; null when the facility shows none or they cannot be read.</summary>
    Task<FacilityConditionsDTO?> GetAsync(Guid facilityId, CancellationToken cancellationToken = default);
    /// <summary>The forecast for the hours ahead; null when there is none or it cannot be read.</summary>
    Task<FacilityConditionsForecastDTO?> GetForecastAsync(Guid facilityId, CancellationToken cancellationToken = default);
    /// <summary>The conditions now for the facilities that have them; failures give an empty list.</summary>
    Task<IReadOnlyList<FacilityConditionsDTO>> GetManyAsync(IReadOnlyCollection<Guid> facilityIds, CancellationToken cancellationToken = default);
}

/// <summary>Conditions from the WebUI host (<c>GET api/facilities/{id}/conditions</c>, <c>GET api/facilities/conditions</c>).</summary>
public sealed class FacilityConditionsHttpService(HttpClient httpClient) : IFacilityConditionsService
{
    public async Task<FacilityConditionsDTO?> GetAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"api/facilities/{facilityId:D}/conditions", cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<FacilityConditionsDTO>(cancellationToken);
    }

    public async Task<FacilityConditionsForecastDTO?> GetForecastAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"api/facilities/{facilityId:D}/conditions/forecast", cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<FacilityConditionsForecastDTO>(cancellationToken);
    }

    public async Task<IReadOnlyList<FacilityConditionsDTO>> GetManyAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken cancellationToken = default)
    {
        if (facilityIds.Count == 0) return [];
        var query = string.Join('&', facilityIds.Distinct().Select(id => $"ids={id:D}"));
        return await httpClient.GetFromJsonAsync<List<FacilityConditionsDTO>>($"api/facilities/conditions?{query}", cancellationToken) ?? [];
    }
}

/// <summary>
/// Conditions as riders read them: SI from the API, shown as kg/m³ (3 decimals), hPa, °C and %. No temperature unit
/// preference exists yet, so temperatures are Celsius everywhere.
/// </summary>
public static class ConditionsFormat
{
    public static string Density(double kilogramsPerCubicMetre, IFormatProvider culture) =>
        kilogramsPerCubicMetre.ToString("N3", culture);

    public static string Pressure(double pascal, IFormatProvider culture) => (pascal / 100).ToString("N0", culture);

    /// <summary>Celsius with one decimal and a true minus sign; a value that rounds to zero shows as 0.0, not −0.0.</summary>
    public static string Temperature(double kelvin, IFormatProvider culture)
    {
        var celsius = Math.Round(kelvin - AirDensity.ZeroCelsius, 1, MidpointRounding.AwayFromZero);
        return (celsius < 0 ? "−" : "") + Math.Abs(celsius).ToString("N1", culture);
    }

    public static string Humidity(double fraction, IFormatProvider culture) => (fraction * 100).ToString("N0", culture);

    public static string Wind(double metresPerSecond, IFormatProvider culture) => metresPerSecond.ToString("N1", culture);

    /// <summary>How far density is from the facility's mean, in percent (negative: thinner air, faster).</summary>
    public static double? DeviationPercent(FacilityConditionsDTO conditions) =>
        conditions is { AirDensity: { } now, AirDensityMean: { } mean } && mean > 0 ? (now / mean - 1) * 100 : null;

    /// <summary>The 16-point compass name of a wind direction (where the wind comes from).</summary>
    public static string Compass(double degrees)
    {
        string[] points = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];
        var index = (int)Math.Round(((degrees % 360) + 360) % 360 / 22.5) % 16;
        return points[index];
    }

    /// <summary>
    /// One line for a facility card: "1.172 kg/m³ · 998 hPa · Hall 22.0 °C · Outside 2.1 °C" indoors, the weather's
    /// temperature and the wind outdoors. Sea-level pressure is labelled as such when the elevation is unknown.
    /// </summary>
    public static string Summary(FacilityConditionsDTO conditions, IFormatProvider culture,
        Microsoft.Extensions.Localization.IStringLocalizer<SharedResource> L)
    {
        var parts = new List<string>();
        if (conditions.AirDensity is { } density) parts.Add($"{Density(density, culture)} kg/m³");
        if (conditions.Pressure is { } pressure) parts.Add($"{Pressure(pressure, culture)} hPa");
        else if (conditions.PressureSeaLevel is { } seaLevel) parts.Add(L["ConditionsPressureSeaLevelShort", Pressure(seaLevel, culture)]);
        if (conditions.Environment == ConditionsEnvironment.Indoor)
        {
            if (conditions.Temperature is { } hall) parts.Add(L["ConditionsHallShort", Temperature(hall, culture)]);
            if (conditions.OutsideTemperature is { } outside) parts.Add(L["ConditionsOutsideShort", Temperature(outside, culture)]);
        }
        else
        {
            if ((conditions.Temperature ?? conditions.OutsideTemperature) is { } temperature) parts.Add($"{Temperature(temperature, culture)} °C");
            if (conditions.WindSpeed is { } wind)
                parts.Add(conditions.WindFromDirection is { } direction
                    ? $"{Wind(wind, culture)} m/s {Compass(direction)}"
                    : $"{Wind(wind, culture)} m/s");
        }
        return string.Join(" · ", parts);
    }

    public static string Signed(double value, IFormatProvider culture) =>
        (value > 0 ? "+" : value < 0 ? "−" : "") + Math.Abs(value).ToString("N1", culture);
}
