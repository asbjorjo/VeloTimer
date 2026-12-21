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
    /// <summary>
    /// New data: the current hour first, then the next few hours (<see cref="MetForecastClient.HoursAhead"/>), and when
    /// MET allows the next request.
    /// </summary>
    public sealed record Updated(IReadOnlyList<MetForecastHour> Hours, DateTimeOffset? Expires, string? LastModified) : MetForecastResult
    {
        public MetForecastHour Hour => Hours[0];
    }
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
    /// <summary>
    /// Hours stored after the current one from each forecast, so every hour gets its own timestep even when a fetch runs
    /// late, a 304 never has to stand in for a new hour, and the forecast read can serve the next two days. Later fetches
    /// overwrite them until each hour begins.
    /// </summary>
    public const int HoursAhead = 48;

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
            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
                return Upcoming(document, now) is { Count: > 0 } hours
                    ? new MetForecastResult.Updated(hours, expires, response.Content.Headers.LastModified?.ToString("R"))
                    : new MetForecastResult.Failed("The forecast had no usable timestep for the current hour.");
            }
            catch (Exception exception) when (exception is JsonException or IOException or HttpRequestException
                                              or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // A truncated or garbled body is a failed fetch like any other: retried after RetryAfterFailure.
                return new MetForecastResult.Failed($"MET's response could not be read: {exception.Message}");
            }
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
    public static MetForecastHour? Current(JsonDocument document, DateTimeOffset now) =>
        Upcoming(document, now) is { Count: > 0 } hours ? hours[0] : null;

    /// <summary>
    /// The current hour's timestep (as <see cref="Current"/>) and the hourly ones after it, up to
    /// <see cref="HoursAhead"/> hours later. Empty when there is no current timestep.
    /// </summary>
    public static IReadOnlyList<MetForecastHour> Upcoming(JsonDocument document, DateTimeOffset now)
    {
        if (CurrentStep(document, now) is not { } current) return [];
        var until = current.Time.AddHours(HoursAhead);
        return [current, .. Steps(document)
            .Where(hour => hour.Time > current.Time && hour.Time <= until && hour.Time.Minute == 0 && hour.Time.Second == 0)
            .DistinctBy(hour => hour.Time)
            .OrderBy(hour => hour.Time)];
    }

    private static IEnumerable<MetForecastHour> Steps(JsonDocument document)
    {
        if (!document.RootElement.TryGetProperty("properties", out var properties) ||
            !properties.TryGetProperty("timeseries", out var series) || series.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var step in series.EnumerateArray())
            if (Parse(step) is { } hour) yield return hour;
    }

    private static MetForecastHour? CurrentStep(JsonDocument document, DateTimeOffset now)
    {
        MetForecastHour? before = null, after = null;
        foreach (var hour in Steps(document))
        {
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
