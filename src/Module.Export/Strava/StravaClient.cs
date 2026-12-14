using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace VeloTime.Module.Export.Strava;

/// <summary>Strava API app settings (section <c>Export:Strava</c>). Export to Strava is off until both are set.</summary>
public sealed class StravaOptions
{
    public const string Section = "Export:Strava";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    /// <summary>The WebUI callback Strava redirects the browser to, for example https://velotime.example/export/strava/callback.</summary>
    public string? RedirectUri { get; set; }
    /// <summary>The token Strava echoes when the push subscription (deauthorizations, deleted activities) is created.</summary>
    public string? WebhookVerifyToken { get; set; }
    /// <summary>When set, webhook events for another subscription are ignored. Not used with
    /// <see cref="ManageWebhookSubscription"/>, which may replace the subscription and so change its ID.</summary>
    public long? WebhookSubscriptionId { get; set; }
    /// <summary>
    /// This environment owns the Strava app's one push subscription: at startup the service creates it, or replaces
    /// one that points elsewhere, with <see cref="WebhookCallbackUrl"/>. Turn it on in one environment only.
    /// </summary>
    public bool ManageWebhookSubscription { get; set; }
    /// <summary>The WebUI's public origin for the webhook; defaults to <see cref="RedirectUri"/>'s.</summary>
    public string? WebhookBaseUrl { get; set; }
    public Uri AuthorizeUri { get; set; } = new("https://www.strava.com/oauth/authorize");
    public Uri ApiBase { get; set; } = new("https://www.strava.com/");

    public bool Configured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(RedirectUri);

    /// <summary>The WebUI's public webhook URL, <c>https://host/webhooks/strava/{verify token}</c>, or null when it
    /// can't be formed.</summary>
    public string? WebhookCallbackUrl
    {
        get
        {
            if (string.IsNullOrEmpty(WebhookVerifyToken)) return null;
            // Only an absolute http(s) origin: a bad setting must not delete the working subscription.
            var origin = !string.IsNullOrWhiteSpace(WebhookBaseUrl) ? WebhookBaseUrl : RedirectUri;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                return null;
            var basePath = string.IsNullOrWhiteSpace(WebhookBaseUrl) ? "" : uri.AbsolutePath.TrimEnd('/');
            return $"{uri.GetLeftPart(UriPartial.Authority)}{basePath}/webhooks/strava/{Uri.EscapeDataString(WebhookVerifyToken)}";
        }
    }
}

/// <summary>A Strava push subscription (developers.strava.com/docs/webhooks).</summary>
public sealed record StravaPushSubscription(long Id, string? CallbackUrl);

/// <summary>Tokens from Strava's token endpoint. <see cref="AthleteId"/> is only set on the first exchange.</summary>
public sealed record StravaTokens(string AccessToken, string RefreshToken, DateTime ExpiresAt, string? AthleteId);

/// <summary>An upload's state. <see cref="DuplicateOf"/> is set when Strava already had the activity.</summary>
public sealed record StravaUpload(string Id, string? ActivityId, string? Error, string? Status, string? DuplicateOf)
{
    public bool Failed => !string.IsNullOrWhiteSpace(Error);
    public bool Ready => ActivityId is not null;
}

/// <summary>A Strava call failed. <see cref="Unauthorized"/> means the grant is gone; <see cref="RateLimited"/>
/// means the 15 minute or daily limit was hit.</summary>
public sealed class StravaException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public bool Unauthorized => Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
    public bool RateLimited => Status == HttpStatusCode.TooManyRequests;
    public bool Permanent => (int)Status is >= 400 and < 500 && !RateLimited;
    public bool NotFound => Status == HttpStatusCode.NotFound;
}

/// <summary>Strava OAuth and uploads (developers.strava.com/docs/uploads, /authentication).</summary>
public sealed partial class StravaClient(HttpClient http, IOptions<StravaOptions> options, StravaRateLimit rateLimit)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private StravaOptions Options => options.Value;

    public Uri AuthorizeUrl(string state)
    {
        var query = string.Join('&',
            $"client_id={Uri.EscapeDataString(Options.ClientId ?? "")}",
            $"redirect_uri={Uri.EscapeDataString(Options.RedirectUri ?? "")}",
            "response_type=code",
            "approval_prompt=auto",
            $"scope={Uri.EscapeDataString(StravaScopes.Requested)}",
            $"state={Uri.EscapeDataString(state)}");
        return new Uri($"{Options.AuthorizeUri}?{query}");
    }

    public Task<StravaTokens> ExchangeCodeAsync(string code, CancellationToken cancellationToken) =>
        TokenAsync(new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["code"] = code }, cancellationToken);

    public Task<StravaTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken) =>
        TokenAsync(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, cancellationToken);

    public async Task DeauthorizeAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Options.ApiBase, "oauth/deauthorize"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["access_token"] = accessToken })
        };
        using var response = await SendAsync(request, cancellationToken);
    }

    public async Task<StravaUpload> UploadAsync(string accessToken, byte[] file, string format, string name, string? description,
        string externalId, CancellationToken cancellationToken, bool hasPositions = false)
    {
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(file);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(fileContent, "file", $"{externalId}.{format}");
        content.Add(new StringContent(format), "data_type");
        content.Add(new StringContent(name), "name");
        if (!string.IsNullOrWhiteSpace(description)) content.Add(new StringContent(description), "description");
        // Without positions the activity is an indoor trainer ride with no map (docs/session-export-plan.md); with them
        // the trainer flag would hide the map (docs/track-map-plan.md "Export with positions").
        if (!hasPositions) content.Add(new StringContent("1"), "trainer");
        content.Add(new StringContent(externalId), "external_id");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Options.ApiBase, "api/v3/uploads")) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await SendAsync(request, cancellationToken);
        return Upload(await response.Content.ReadFromJsonAsync<UploadResponse>(Json, cancellationToken));
    }

    public async Task<StravaUpload> GetUploadAsync(string accessToken, string uploadId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Options.ApiBase, $"api/v3/uploads/{Uri.EscapeDataString(uploadId)}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await SendAsync(request, cancellationToken);
        return Upload(await response.Content.ReadFromJsonAsync<UploadResponse>(Json, cancellationToken));
    }

    /// <summary>
    /// Updates an activity's title and description (<c>PUT /activities/{id}</c>, the only change Strava allows after an
    /// upload). A 404 means the activity is gone.
    /// </summary>
    public async Task UpdateActivityAsync(string accessToken, string activityId, string name, string? description,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(Options.ApiBase, $"api/v3/activities/{Uri.EscapeDataString(activityId)}"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = name, ["description"] = description ?? "" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await SendAsync(request, cancellationToken);
    }

    /// <summary>The app's push subscriptions (Strava allows one).</summary>
    public async Task<IReadOnlyList<StravaPushSubscription>> GetPushSubscriptionsAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Options.ApiBase, $"api/v3/push_subscriptions?{AppQuery()}"));
        using var response = await SendAsync(request, cancellationToken);
        var subscriptions = await response.Content.ReadFromJsonAsync<List<PushSubscriptionResponse>>(Json, cancellationToken) ?? [];
        return subscriptions.Select(s => new StravaPushSubscription(s.Id, s.CallbackUrl)).ToList();
    }

    /// <summary>Creates the push subscription. Strava checks the callback first: it must answer with the challenge.</summary>
    public async Task<long> CreatePushSubscriptionAsync(string callbackUrl, string verifyToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Options.ApiBase, "api/v3/push_subscriptions"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = Options.ClientId ?? "",
                ["client_secret"] = Options.ClientSecret ?? "",
                ["callback_url"] = callbackUrl,
                ["verify_token"] = verifyToken,
            })
        };
        using var response = await SendAsync(request, cancellationToken);
        var created = await response.Content.ReadFromJsonAsync<PushSubscriptionResponse>(Json, cancellationToken)
            ?? throw new StravaException(HttpStatusCode.BadGateway, "Strava returned no subscription.");
        return created.Id;
    }

    public async Task DeletePushSubscriptionAsync(long id, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete,
            new Uri(Options.ApiBase, $"api/v3/push_subscriptions/{id.ToString(CultureInfo.InvariantCulture)}?{AppQuery()}"));
        using var response = await SendAsync(request, cancellationToken);
    }

    // Strava takes the app credentials in the query for these two calls; .NET logs and OpenTelemetry redact query values.
    private string AppQuery() =>
        $"client_id={Uri.EscapeDataString(Options.ClientId ?? "")}&client_secret={Uri.EscapeDataString(Options.ClientSecret ?? "")}";

    private async Task<StravaTokens> TokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        form["client_id"] = Options.ClientId ?? "";
        form["client_secret"] = Options.ClientSecret ?? "";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Options.ApiBase, "oauth/token")) { Content = new FormUrlEncodedContent(form) };
        using var response = await SendAsync(request, cancellationToken);
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(Json, cancellationToken)
            ?? throw new StravaException(HttpStatusCode.BadGateway, "Strava returned no token.");
        if (string.IsNullOrWhiteSpace(token.AccessToken) || string.IsNullOrWhiteSpace(token.RefreshToken))
            throw new StravaException(HttpStatusCode.BadGateway, "Strava returned an incomplete token.");
        return new StravaTokens(token.AccessToken, token.RefreshToken, DateTimeOffset.FromUnixTimeSeconds(token.ExpiresAt).UtcDateTime,
            token.Athlete?.Id?.ToString(CultureInfo.InvariantCulture));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await http.SendAsync(request, cancellationToken);
        rateLimit.Observe(response);
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.Dispose();
        throw new StravaException(status, $"Strava answered {(int)status}: {Truncate(body, 300)}");
    }

    private static StravaUpload Upload(UploadResponse? upload)
    {
        if (upload is null) throw new StravaException(HttpStatusCode.BadGateway, "Strava returned no upload.");
        var duplicate = upload.Error is { } error && error.Contains("duplicate", StringComparison.OrdinalIgnoreCase)
            ? DuplicateActivity().Match(error) is { Success: true } match ? match.Groups[1].Value : ""
            : null;
        var id = upload.IdStr ?? upload.Id?.ToString(CultureInfo.InvariantCulture) ?? "";
        var activity = upload.ActivityId?.ToString(CultureInfo.InvariantCulture);
        // Still processing but nothing to follow: treat as a failed call so the worker's bounded retries apply.
        if (id.Length == 0 && activity is null && string.IsNullOrWhiteSpace(upload.Error))
            throw new StravaException(HttpStatusCode.BadGateway, "Strava returned an upload without an id.");
        return new StravaUpload(id, activity, upload.Error, upload.Status, duplicate);
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    [GeneratedRegex(@"activit(?:y|ies)/?\D{0,4}(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex DuplicateActivity();

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_at")] long ExpiresAt,
        [property: JsonPropertyName("athlete")] TokenAthlete? Athlete);

    private sealed record PushSubscriptionResponse(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("callback_url")] string? CallbackUrl);

    private sealed record TokenAthlete([property: JsonPropertyName("id")] long? Id);

    private sealed record UploadResponse(
        [property: JsonPropertyName("id")] long? Id,
        [property: JsonPropertyName("id_str")] string? IdStr,
        [property: JsonPropertyName("activity_id")] long? ActivityId,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("status")] string? Status);
}

public static class StravaScopes
{
    public const string Upload = "activity:write";
    public const string Requested = "read,activity:write";

    public static bool AllowsUpload(string? granted) =>
        (granted ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(Upload);
}
