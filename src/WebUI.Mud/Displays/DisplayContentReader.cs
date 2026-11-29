using System.Net;
using System.Text.Json;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;

namespace VeloTime.WebUI.Mud.Displays;

/// <summary>
/// Anonymous reads of a display's composed content and assets from the Displays API, with the conditional request
/// passed through. The generated client is not used here: it cannot send If-None-Match or surface the ETag, and the
/// screen needs the upstream bytes as they are.
/// </summary>
public sealed class DisplayContentReader(IHttpClientFactory httpClients)
{
    public const string ClientName = "displays-anonymous";
    /// <summary>Total time for one upstream read, below display.js's 10 s request timeout.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public enum Outcome { Ok, NotModified, NotFound }

    /// <summary>On <see cref="Outcome.Ok"/>, <see cref="Content"/> is the parsed <see cref="Body"/> and never null.</summary>
    public sealed record ContentResult(Outcome Outcome, string? ETag, byte[] Body, DisplayContentDTO? Content = null);

    public sealed record AssetResult(Outcome Outcome, HttpResponseMessage Response) : IDisposable
    {
        public void Dispose() => Response.Dispose();
    }

    /// <summary>
    /// Unknown, disabled or malformed slug: NotFound. Any other failure throws, including a 200 whose body is not a
    /// content document (malformed JSON throws <see cref="JsonException"/>; a JSON <c>null</c> throws
    /// <see cref="HttpRequestException"/>), so callers treat it as an unavailable dependency.
    /// </summary>
    public async Task<ContentResult> ReadContentAsync(string slug, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        if (!DisplayRules.IsValidSlug(slug)) return new(Outcome.NotFound, null, []);
        using var request = new HttpRequestMessage(HttpMethod.Get, DisplayRoutes.ContentBySlugPath(slug));
        if (!string.IsNullOrWhiteSpace(ifNoneMatch)) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        using var response = await Client().SendAsync(request, cancellationToken);
        var etag = response.Headers.ETag?.ToString();
        switch (response.StatusCode)
        {
            case HttpStatusCode.NotModified: return new(Outcome.NotModified, etag, []);
            case HttpStatusCode.NotFound: return new(Outcome.NotFound, null, []);
            case HttpStatusCode.OK:
                var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
                var content = JsonSerializer.Deserialize<DisplayContentDTO>(body, Json)
                    ?? throw new HttpRequestException("Displays answered 200 without a content document.", null, response.StatusCode);
                return new(Outcome.Ok, etag, body, content);
            default:
                throw new HttpRequestException($"Displays answered {(int)response.StatusCode}.", null, response.StatusCode);
        }
    }

    /// <summary>The caller owns the result and streams its body; NotFound and NotModified carry no body.</summary>
    public async Task<AssetResult> ReadAssetAsync(Guid id, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DisplayRoutes.AssetContentPath(id));
        if (!string.IsNullOrWhiteSpace(ifNoneMatch)) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        var response = await Client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var outcome = response.StatusCode switch
        {
            HttpStatusCode.OK => Outcome.Ok,
            HttpStatusCode.NotModified => Outcome.NotModified,
            HttpStatusCode.NotFound => Outcome.NotFound,
            _ => (Outcome?)null
        };
        if (outcome is null)
        {
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"Displays answered {(int)status}.", null, status);
        }
        return new(outcome.Value, response);
    }

    private HttpClient Client() => httpClients.CreateClient(ClientName);
}
