using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using VeloTime.Module.Conditions.Interface;

namespace VeloTime.Module.Conditions.Met;

/// <summary>The forecast for one hour, converted to SI (kelvin, pascal, fraction).</summary>
public sealed record MetForecastHour(DateTimeOffset Time, double Temperature, double RelativeHumidity, double PressureSeaLevel,
    double? WindSpeed, double? WindFromDirection);

/// <summary>What one Locationforecast request gave.</summary>
public abstract record MetForecastResult
{
    /// <summary>New data, with the hour to store and when MET allows the next request.</summary>
    public sealed record Updated(MetForecastHour Hour, DateTimeOffset? Expires, string? LastModified) : MetForecastResult;
    /// <summary>304: nothing changed since <c>If-Modified-Since</c>.</summary>
    public sealed record NotModified(DateTimeOffset? Expires) : MetForecastResult;
    /// <summary>The request failed; try again no sooner than <paramref name="RetryAfter"/> when MET says so.</summary>
    public sealed record Failed(string Error, TimeSpan? RetryAfter = null) : MetForecastResult;
}

/// <summary>
/// MET Norway Locationforecast 2.0 <c>compact</c> (https://docs.api.met.no/doc/locationforecast/HowTO), called from the
/// server only, as MET's terms ask: an identifying User-Agent with a contact, at most 4 decimals in coordinates,
/// <c>If-Modified-Since</c>, and no request before <c>Expires</c> (enforced by the caller's schedule).
/// </summary>
public sealed class MetForecastClient(HttpClient http)
{
    public const string HttpClientName = "met-locationforecast";
    public static readonly Uri BaseAddress = new("https://api.met.no/weatherapi/locationforecast/2.0/");

    /// <summary>The request path for a place; coordinates truncated to 4 decimals and the altitude to whole metres.</summary>
    public static string Query(double latitude, double longitude, double? elevation)
    {
        static string Coordinate(double value) =>
            (Math.Truncate(value * 10000) / 10000).ToString("0.####", CultureInfo.InvariantCulture);
        var query = $"compact?lat={Coordinate(latitude)}&lon={Coordinate(longitude)}";
        return elevation is { } metres ? query + $"&altitude={Math.Round(metres).ToString("0", CultureInfo.InvariantCulture)}" : query;
    }

    public async Task<MetForecastResult> FetchAsync(string query, string? ifModifiedSince, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, query);
        if (ifModifiedSince is not null && DateTimeOffset.TryParse(ifModifiedSince, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var since))
            request.Headers.IfModifiedSince = since;
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new MetForecastResult.Failed(exception.Message);
        }
        using (response)
        {
            var expires = response.Content.Headers.Expires;
            if (response.StatusCode == HttpStatusCode.NotModified) return new MetForecastResult.NotModified(expires);
            if (!response.IsSuccessStatusCode)
                return new MetForecastResult.Failed($"MET answered {(int)response.StatusCode}.", RetryAfter(response, now));
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
            return Current(document, now) is { } hour
                ? new MetForecastResult.Updated(hour, expires, response.Content.Headers.LastModified?.ToString("R"))
                : new MetForecastResult.Failed("The forecast had no usable timestep for the current hour.");
        }
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response, DateTimeOffset now) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - now,
        _ => response.StatusCode == HttpStatusCode.TooManyRequests ? TimeSpan.FromHours(1) : null,
    };

    /// <summary>
    /// The timestep for the current hour: the latest one at or before <paramref name="now"/>, or the first one when the
    /// series starts within the hour ahead. Null when the document has neither or lacks the values.
    /// </summary>
    public static MetForecastHour? Current(JsonDocument document, DateTimeOffset now)
    {
        if (!document.RootElement.TryGetProperty("properties", out var properties) ||
            !properties.TryGetProperty("timeseries", out var series) || series.ValueKind != JsonValueKind.Array)
            return null;
        MetForecastHour? before = null, after = null;
        foreach (var step in series.EnumerateArray())
        {
            if (Parse(step) is not { } hour) continue;
            if (hour.Time <= now)
            {
                if (before is null || hour.Time > before.Time) before = hour;
            }
            else if (hour.Time - now <= TimeSpan.FromHours(1) && (after is null || hour.Time < after.Time)) after = hour;
        }
        return before ?? after;
    }

    private static MetForecastHour? Parse(JsonElement step)
    {
        if (!step.TryGetProperty("time", out var timeValue) || timeValue.GetString() is not { } text ||
            !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ||
            !step.TryGetProperty("data", out var data) || !data.TryGetProperty("instant", out var instant) ||
            !instant.TryGetProperty("details", out var details))
            return null;
        var temperature = Number(details, "air_temperature");
        var humidity = Number(details, "relative_humidity");
        var pressure = Number(details, "air_pressure_at_sea_level");
        if (temperature is null || humidity is null || pressure is null) return null;
        return new MetForecastHour(time.ToUniversalTime(), temperature.Value + AirDensity.ZeroCelsius,
            Math.Clamp(humidity.Value / 100, 0, 1), pressure.Value * 100,
            Number(details, "wind_speed"), Number(details, "wind_from_direction"));
    }

    private static double? Number(JsonElement details, string name) =>
        details.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            && double.IsFinite(number) ? number : null;
}
