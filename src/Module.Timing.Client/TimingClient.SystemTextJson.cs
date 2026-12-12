using System.Net.Http.Json;
using System.Text.Json;

namespace VeloTime.Module.Timing.Client;

public partial interface ITimingClient
{
    /// <summary>
    /// Sends a request to the Timing API and reads the answer with System.Text.Json instead of the generated Newtonsoft
    /// code. Use it for responses that carry free-form JSON (agent settings), which Newtonsoft would re-parse: numbers
    /// rounded to double and date-like strings turned into dates. Throws <see cref="ApiException"/> on an error status,
    /// like the generated methods.
    /// </summary>
    Task<T> SendSystemTextJsonAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken);
}

public partial class TimingClient
{
    private static readonly JsonSerializerOptions SystemTextJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<T> SendSystemTextJsonAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Accept.Add(new("application/json"));
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: SystemTextJsonOptions);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var headers = response.Headers.Concat(response.Content.Headers).ToDictionary(h => h.Key, h => h.Value);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
            throw new ApiException("The HTTP status code of the response was not expected (" + status + ").", status, text, headers, null);
        try
        {
            return JsonSerializer.Deserialize<T>(text, SystemTextJsonOptions)
                ?? throw new ApiException("Response was null which was not expected.", status, text, headers, null);
        }
        catch (JsonException exception)
        {
            throw new ApiException("Could not deserialize the response body as " + typeof(T).FullName + ".", status, text, headers, exception);
        }
    }
}
