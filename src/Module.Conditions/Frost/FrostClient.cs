using System.Globalization;
using System.Net;
using System.Text.Json;
using VeloTime.Module.Conditions.Interface;

namespace VeloTime.Module.Conditions.Frost;

/// <summary>A weather station Frost offers, with its distance from the place asked about.</summary>
public sealed record FrostStation(string Id, string? Name, double Distance, double? Elevation);

/// <summary>One station hour, converted to SI (kelvin, pascal, fraction). Hours missing a value are left out.</summary>
public sealed record FrostHour(DateTimeOffset Time, double Temperature, double RelativeHumidity, double PressureSeaLevel,
    double? WindSpeed, double? WindFromDirection);

/// <summary>A station's hourly observations for a range, and how many series Frost sent (complete hours or not).</summary>
public sealed record FrostObservations(IReadOnlyList<FrostHour> Hours, int Series);

/// <summary>What one Frost request gave.</summary>
public abstract record FrostResult<T>
{
    public sealed record Ok(T Value) : FrostResult<T>;
    /// <summary>Frost found nothing (<c>412</c> or <c>404</c>); <paramref name="Reason"/> is its explanation, for the log.</summary>
    public sealed record NoData(string Reason) : FrostResult<T>;
    /// <summary>The request failed; try again no sooner than <paramref name="RetryAfter"/> when Frost says so.</summary>
    public sealed record Failed(string Error, TimeSpan? RetryAfter = null) : FrostResult<T>;
}

/// <summary>
/// MET Norway Frost v0 (https://frost.met.no/howto.html): the nearest stations with sea-level air pressure, and their
/// hourly observations. Authenticates with the client id as the basic-auth user name and no password.
/// </summary>
public sealed class FrostClient(HttpClient http)
{
    public const string HttpClientName = "met-frost";
    public static readonly Uri BaseAddress = new("https://frost.met.no/");
    /// <summary>The elements read from each station; the first three are needed for a reading.</summary>
    public const string Elements = "air_temperature,relative_humidity,air_pressure_at_sea_level,wind_speed,wind_from_direction";
    /// <summary>The elements a station must observe every hour to give readings.</summary>
    public static readonly string[] RequiredElements = ["air_temperature", "relative_humidity", "air_pressure_at_sea_level"];
    private const string PressureElement = "air_pressure_at_sea_level";
    private const int NearestCount = 5;

    private static string Coordinate(double value) =>
        (Math.Truncate(value * 10000) / 10000).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>The request path for the stations nearest a place that observe sea-level air pressure.</summary>
    public static string StationsQuery(double latitude, double longitude) =>
        $"sources/v0.jsonld?types=SensorSystem&elements={PressureElement}"
        + $"&geometry={Uri.EscapeDataString($"nearest(POINT({Coordinate(longitude)} {Coordinate(latitude)}))")}&nearestmaxcount={NearestCount}";

    /// <summary>The request path for which of the stations have hourly series of every required element.</summary>
    public static string AvailableQuery(IEnumerable<string> stations) =>
        $"observations/availableTimeSeries/v0.jsonld?sources={Uri.EscapeDataString(string.Join(',', stations))}"
        + $"&elements={Uri.EscapeDataString(string.Join(',', RequiredElements))}&timeresolutions=PT1H";

    /// <summary>The request path for a station's hourly observations in [from, to).</summary>
    public static string ObservationsQuery(string station, DateTimeOffset from, DateTimeOffset to) =>
        $"observations/v0.jsonld?sources={Uri.EscapeDataString(station)}"
        + $"&referencetime={Uri.EscapeDataString($"{Time(from)}/{Time(to)}")}"
        + $"&elements={Uri.EscapeDataString(Elements)}&timeresolutions=PT1H&timeoffsets=default&levels=default";

    private static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The stations near a place, nearest first, that are still in service.</summary>
    public async Task<FrostResult<IReadOnlyList<FrostStation>>> StationsAsync(double latitude, double longitude, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await GetAsync(StationsQuery(latitude, longitude), now, document => (IReadOnlyList<FrostStation>)Stations(document, now), cancellationToken);

    /// <summary>Which of the stations still observe every required element hourly.</summary>
    public async Task<FrostResult<IReadOnlySet<string>>> CompleteStationsAsync(IReadOnlyCollection<string> stations, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await GetAsync(AvailableQuery(stations), now, document => (IReadOnlySet<string>)Complete(document, now), cancellationToken);

    /// <summary>A station's hours in [from, to).</summary>
    public async Task<FrostResult<FrostObservations>> ObservationsAsync(string station, DateTimeOffset from, DateTimeOffset to,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        await GetAsync(ObservationsQuery(station, from, to), now, document => Observations(document), cancellationToken);

    private async Task<FrostResult<T>> GetAsync<T>(string query, DateTimeOffset now, Func<JsonDocument, T> read,
        CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(query, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new FrostResult<T>.Failed(exception.Message);
        }
        using (response)
        {
            // Frost answers 412 when the query is valid but nothing matches, and 404 when nothing is found. Its error
            // body says why, which tells a gap in the data from a query it rejected.
            if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.NotFound)
            {
                var reason = await response.Content.ReadAsStringAsync(cancellationToken);
                return new FrostResult<T>.NoData($"{(int)response.StatusCode}: {(reason.Length > 300 ? reason[..300] : reason)}");
            }
            if (!response.IsSuccessStatusCode)
            {
                var reason = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? "Frost refused the client id." : $"Frost answered {(int)response.StatusCode}.";
                return new FrostResult<T>.Failed(reason, RetryAfter(response, now));
            }
            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
                return new FrostResult<T>.Ok(read(document));
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                return new FrostResult<T>.Failed($"Frost's answer could not be read: {exception.Message}");
            }
        }
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response, DateTimeOffset now) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } when date > now => date - now,
        _ => null,
    };

    /// <summary>Reads the stations, nearest first, leaving out those whose validity has ended.</summary>
    public static List<FrostStation> Stations(JsonDocument document, DateTimeOffset now)
    {
        var stations = new List<FrostStation>();
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return stations;
        foreach (var source in data.EnumerateArray())
        {
            if (!source.TryGetProperty("id", out var id) || id.GetString() is not { Length: > 0 } stationId) continue;
            if (source.TryGetProperty("validTo", out var validTo) && validTo.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(validTo.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until)
                && until <= now)
                continue;
            // Frost gives the distance in kilometres.
            var distance = source.TryGetProperty("distance", out var km) && km.ValueKind == JsonValueKind.Number ? km.GetDouble() * 1000 : double.MaxValue;
            double? elevation = source.TryGetProperty("masl", out var masl) && masl.ValueKind == JsonValueKind.Number ? masl.GetDouble() : null;
            var name = source.TryGetProperty("name", out var stationName) && stationName.ValueKind == JsonValueKind.String ? stationName.GetString() : null;
            stations.Add(new FrostStation(stationId, name, distance, elevation));
        }
        return stations.OrderBy(station => station.Distance).ToList();
    }

    /// <summary>
    /// The stations (ids without the sensor suffix) whose main sensor has a current hourly series of every required
    /// element, from an <c>availableTimeSeries</c> answer.
    /// </summary>
    public static HashSet<string> Complete(JsonDocument document, DateTimeOffset now)
    {
        var elements = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        foreach (var series in data.EnumerateArray())
        {
            if (!series.TryGetProperty("sourceId", out var sourceId) || sourceId.GetString() is not { Length: > 0 } id) continue;
            if (!MainSensor(id) || !MainSeries(series)) continue;
            if (series.TryGetProperty("timeResolution", out var resolution) && resolution.GetString() is { } step && step != "PT1H") continue;
            if (series.TryGetProperty("validTo", out var validTo) && validTo.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(validTo.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until)
                && until <= now)
                continue;
            if (!series.TryGetProperty("elementId", out var element) || element.GetString() is not { } name) continue;
            var station = id.Split(':')[0];
            if (!elements.TryGetValue(station, out var names)) elements[station] = names = [];
            names.Add(name);
        }
        return elements.Where(station => RequiredElements.All(station.Value.Contains)).Select(station => station.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The station's recommended sensor: <c>SN18700:0</c>, or an id without a sensor number.</summary>
    private static bool MainSensor(string sourceId) => !sourceId.Contains(':') || sourceId.EndsWith(":0", StringComparison.Ordinal);

    /// <summary>The recommended series (<c>timeSeriesId</c> 0, or none given).</summary>
    private static bool MainSeries(JsonElement item) =>
        !item.TryGetProperty("timeSeriesId", out var series) || series.ValueKind != JsonValueKind.Number || series.GetInt32() == 0;

    public static FrostObservations Observations(JsonDocument document) =>
        new(Hours(document), document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? data.GetArrayLength() : 0);

    /// <summary>
    /// Reads hourly observations into hours. Only the station's main sensor (<c>:0</c>) and series (<c>timeSeriesId</c>
    /// 0), hourly values and values that passed quality control (codes 0 to 4, or no code yet) are used; an hour without
    /// temperature, humidity and sea-level pressure is left out. Below a day's resolution <c>referenceTime</c> is the
    /// observation time, so <c>timeOffset</c> is not added (https://frost.met.no/concepts2.html).
    /// </summary>
    public static List<FrostHour> Hours(JsonDocument document)
    {
        var hours = new SortedDictionary<DateTimeOffset, Dictionary<string, double>>();
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        foreach (var item in data.EnumerateArray())
        {
            if (item.TryGetProperty("sourceId", out var sourceId) && sourceId.GetString() is { } id && !MainSensor(id))
                continue;
            if (!item.TryGetProperty("referenceTime", out var reference)
                || !DateTimeOffset.TryParse(reference.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                || !item.TryGetProperty("observations", out var observations) || observations.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var observation in observations.EnumerateArray())
            {
                if (!observation.TryGetProperty("elementId", out var element) || element.GetString() is not { } name) continue;
                if (!observation.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Number) continue;
                if (observation.TryGetProperty("timeResolution", out var resolution) && resolution.GetString() is { } step && step != "PT1H") continue;
                if (observation.TryGetProperty("qualityCode", out var quality) && quality.ValueKind == JsonValueKind.Number && quality.GetInt32() > 4) continue;
                if (!MainSeries(observation)) continue;
                var at = time;
                var hour = new DateTimeOffset(at.UtcDateTime.Year, at.UtcDateTime.Month, at.UtcDateTime.Day, at.UtcDateTime.Hour, 0, 0, TimeSpan.Zero);
                if (!hours.TryGetValue(hour, out var values)) hours[hour] = values = [];
                values.TryAdd(name, value.GetDouble());
            }
        }
        var result = new List<FrostHour>();
        foreach (var (time, values) in hours)
        {
            if (!values.TryGetValue("air_temperature", out var celsius)
                || !values.TryGetValue("relative_humidity", out var percent)
                || !values.TryGetValue(PressureElement, out var hectopascal))
                continue;
            result.Add(new FrostHour(time, celsius + AirDensity.ZeroCelsius, Math.Clamp(percent / 100, 0, 1), hectopascal * 100,
                values.TryGetValue("wind_speed", out var speed) ? speed : null,
                values.TryGetValue("wind_from_direction", out var direction) ? direction : null));
        }
        return result;
    }
}
