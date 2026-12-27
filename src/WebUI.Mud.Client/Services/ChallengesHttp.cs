using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>Calls the BFF challenge routes; a refusal becomes a <see cref="ChallengeUiException"/>.</summary>
internal sealed class ChallengesHttp(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T> Request<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await Send(method, path, body, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? throw new ChallengeUiException(503, ChallengeUiCodes.RequestFailed);
    }

    public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response) throw await Failure(response, ct);
    }

    /// <summary>Reads the BFF problem body: <c>code</c> and <c>errors</c>.</summary>
    private static async Task<ChallengeUiException> Failure(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var code = ChallengeUiCodes.ForStatus(status);
        Dictionary<string, string[]>? errors = null;
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = problem.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text) code = text;
                if (root.TryGetProperty("errors", out var fields) && fields.ValueKind == JsonValueKind.Object)
                    errors = fields.Deserialize<Dictionary<string, string[]>>(Json);
            }
        }
        catch (JsonException) { }
        return new(status, code, errors);
    }
}
