using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.Conditions;

/// <summary>
/// A rider's results against atmospheric conditions (docs/atmospheric-conditions-plan.md, phase 3). <c>riderId</c> null
/// is the signed-in rider; a rider id reads that rider as their coach, as <see cref="IRiderSessionService"/> does.
/// </summary>
public interface IRiderConditionsService
{
    /// <summary>The conditions during a session; null when none were recorded or the session is not the rider's.</summary>
    Task<RiderSessionConditionsDTO?> GetSessionAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>The rider's best result per session for an item against air density; <paramref name="from"/>/<paramref name="to"/>
    /// keep sessions overlapping that range, and <paramref name="reference"/> picks the conditions adjusted times normalise to
    /// (null: each result's own facility's average).</summary>
    Task<RiderConditionsAnalysisDTO> GetAnalysisAsync(Guid? riderId, Guid statisticsItemId, DateTimeOffset? from, DateTimeOffset? to,
        RiderConditionsReference? reference = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// The conditions a rider analysis normalises adjusted times to (api/rider-sessions-contract.md, "Conditions"): a facility
/// (null: each result's own) with its average or current conditions, or custom values in SI units (kg/m³, metres, Pa, K,
/// relative humidity as a fraction). The API accepts custom values only in its meaningful combinations; see
/// <see cref="CustomInput"/>.
/// </summary>
public sealed record RiderConditionsReference(Guid? FacilityId = null, bool Current = false, double? AirDensity = null,
    double? Elevation = null, double? Pressure = null, double? SeaLevelPressure = null, double? Temperature = null,
    double? RelativeHumidity = null)
{
    public bool IsCustom => AirDensity is not null || Elevation is not null || Pressure is not null || SeaLevelPressure is not null
        || Temperature is not null || RelativeHumidity is not null;

    /// <summary>The query string parameters (each starting with <c>&amp;</c>); empty for the default.</summary>
    public string Query()
    {
        var parts = new List<string>();
        if (FacilityId is { } facility) parts.Add($"referenceFacilityId={facility:D}");
        if (Current) parts.Add("referenceConditions=Current");
        Add(parts, "referenceAirDensity", AirDensity);
        Add(parts, "referenceElevation", Elevation);
        Add(parts, "referencePressure", Pressure);
        Add(parts, "referenceSeaLevelPressure", SeaLevelPressure);
        Add(parts, "referenceTemperature", Temperature);
        Add(parts, "referenceHumidity", RelativeHumidity);
        return string.Concat(parts.Select(part => "&" + part));
    }

    private static void Add(List<string> parts, string name, double? value)
    {
        if (value is { } v) parts.Add($"{name}={v.ToString("R", CultureInfo.InvariantCulture)}");
    }
}

/// <summary>The meaningful combinations of custom reference values the analysis accepts.</summary>
public enum CustomInput
{
    /// <summary>An elevation: the standard atmosphere there.</summary>
    Elevation,
    /// <summary>An elevation and a temperature: the standard atmosphere's pressure there.</summary>
    ElevationTemperature,
    /// <summary>Pressure at the track and a temperature.</summary>
    PressureTemperature,
    /// <summary>Sea-level pressure (as weather reports give it), an elevation and a temperature.</summary>
    SeaLevelPressure,
    /// <summary>An air density.</summary>
    AirDensity,
}

/// <summary>Shared routes for the BFF and its browser client.</summary>
public static class RiderConditionsRoutes
{
    /// <summary>Sessions the analysis reads at most, newest first.</summary>
    public const int AnalysisSessions = 200;

    public static string SessionUrl(Guid sessionId, Guid? riderId = null) =>
        $"{RiderSessionRoutes.SessionsUrl(riderId)}/{sessionId:D}/conditions";

    public static string AnalysisUrl(Guid statisticsItemId, Guid? riderId = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        RiderConditionsReference? reference = null) =>
        $"{RiderSessionRoutes.Root(riderId)}/items/{statisticsItemId:D}/conditions?limit={AnalysisSessions}"
        + (from is { } start ? $"&from={Instant(start)}" : "")
        + (to is { } end ? $"&to={Instant(end)}" : "")
        + (reference?.Query() ?? "");

    /// <summary>The Conditions analysis page, for the signed-in rider or, under <c>/coach/riders/{id}</c>, a coached rider.</summary>
    public static string Page(Guid? riderId) => riderId is { } rider ? $"{RiderRoutes.CoachRider(rider)}/conditions" : RiderRoutes.Conditions;

    private static string Instant(DateTimeOffset value) =>
        Uri.EscapeDataString(value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
}

/// <summary>The rider's conditions from the WebUI host.</summary>
public sealed class RiderConditionsHttpService(HttpClient httpClient) : IRiderConditionsService
{
    public async Task<RiderSessionConditionsDTO?> GetSessionAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(RiderConditionsRoutes.SessionUrl(sessionId, riderId), cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RiderSessionConditionsDTO>(cancellationToken);
    }

    public async Task<RiderConditionsAnalysisDTO> GetAnalysisAsync(Guid? riderId, Guid statisticsItemId, DateTimeOffset? from,
        DateTimeOffset? to, RiderConditionsReference? reference = null, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(RiderConditionsRoutes.AnalysisUrl(statisticsItemId, riderId, from, to, reference),
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new HttpRequestException(await ProblemDetail(response, cancellationToken), null, HttpStatusCode.BadRequest);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RiderConditionsAnalysisDTO>(cancellationToken)
            ?? new RiderConditionsAnalysisDTO(statisticsItemId, 0, 0, [], [], 0.01);
    }

    private static async Task<string?> ProblemDetail(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            return document.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

/// <summary>The density of a custom reference, computed as the Statistics analysis does (for the picker's preview).</summary>
public static class ConditionsReferenceDensity
{
    public static double? Of(RiderConditionsReference reference)
    {
        var humidity = reference.RelativeHumidity ?? 0;
        return reference switch
        {
            { AirDensity: { } density } => density,
            { Pressure: { } pressure, Temperature: { } temperature } => VeloTime.Module.Conditions.Interface.AirDensity.Of(pressure, temperature, humidity),
            { SeaLevelPressure: { } seaLevel, Elevation: { } elevation, Temperature: { } temperature } =>
                VeloTime.Module.Conditions.Interface.AirDensity.Of(
                    VeloTime.Module.Conditions.Interface.AirDensity.StationPressure(seaLevel, elevation, temperature), temperature, humidity),
            { Elevation: { } elevation } => VeloTime.Module.Conditions.Interface.AirDensity.Of(
                VeloTime.Module.Conditions.Interface.AirDensity.StandardPressure(elevation),
                reference.Temperature ?? VeloTime.Module.Conditions.Interface.AirDensity.StandardTemperature(elevation), humidity),
            _ => null,
        };
    }
}
