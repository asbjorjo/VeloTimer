using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Primitives;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.WebUI.Mud.Access;
using VeloTime.WebUI.Mud.Caching;
using VeloTime.WebUI.Mud.Client.Components.Displays;
using VeloTime.WebUI.Mud.Components.Displays;
using VeloTime.WebUI.Mud.Displays;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// Info screens (docs/info-screens-plan.md, "Screens, refresh and preview"): the static screen document, its page
/// fragments for display.js, the no-JavaScript basic screen (one page per document, chained by meta refresh), the
/// content JSON and the asset proxy. All anonymous GETs that never read or write
/// cookies, so no antiforgery and nothing for the cookie register. Upstream ETags pass through.
/// </summary>
internal static class DisplayScreenEndpoints
{
    internal const string ScreenRoute = "/d/{slug}";
    /// <summary>The no-JavaScript screen (page 0) and its following pages, chained by meta refresh.</summary>
    internal const string BasicScreenRoute = "/d/{slug}/b";
    internal const string BasicScreenPageRoute = "/d/{slug}/b/{page:int}";
    /// <summary>The earlier, longer screen addresses: redirects to the short ones, so set-up TVs keep working.</summary>
    internal const string LegacyScreenRoute = "/display/{slug}";
    internal const string LegacyBasicScreenRoute = "/display/{slug}/basic";
    internal const string LegacyBasicScreenPageRoute = "/display/{slug}/basic/{page:int}";
    internal const string ContentRoute = "/bff/displays/{slug}/content";
    internal const string FrameRoute = "/bff/displays/{slug}/frame";
    internal const string AssetRoute = "/bff/displays/assets/{id:guid}";
    /// <summary>Response header on a 200 frame: the display version, so the screen reloads after a save.</summary>
    internal const string VersionHeader = "X-Display-Version";
    /// <summary>
    /// Marks every <c>/d/{slug}</c> answer (screen, 404 and 503 pages) as VeloTime's, so display.js reloads
    /// only when the reload lands on a page that can carry on, never on a proxy or ingress error page.
    /// </summary>
    internal const string MarkerHeader = "X-VeloTime-Display";
    internal const string AssetSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:";
    internal const string ScreenSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; " +
        "base-uri 'none'; form-action 'none'; frame-ancestors 'self'";
    internal const int UnavailableRetrySeconds = 30;
    internal const int NotFoundRetrySeconds = 300;
    /// <summary>How often an inactive screen checks whether it was switched on.</summary>
    internal const int InactiveRetrySeconds = 60;
    /// <summary>How often a refused screen checks whether its network was allowed.</summary>
    internal const int RestrictedRetrySeconds = 60;

    /// <summary>Changes with every WebUI build, so a deployment re-renders frames whose content did not change.</summary>
    private static readonly string Build = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        typeof(DisplayScreenEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(DisplayScreenEndpoints).Assembly.ManifestModule.ModuleVersionId.ToString())))[..8].ToLowerInvariant();

    internal static void MapDisplayScreenEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Public screens never use the viewer's grants: a signed-in browser must not make them wait on Access.
        // Screens, frames and content are the same for every viewer: shared through the output cache
        // (PublicOutputCache.Displays), so many kiosks on one screen cost one Displays read and one render per window.
        endpoints.MapGet(ScreenRoute, Screen).AllowAnonymous().ExcludeFromDescription().WithMetadata(SkipAccessClaimsMetadata.Instance)
            .WithMetadata(DisplayAccessMetadata.Instance).CacheOutput(PublicOutputCache.Displays);
        endpoints.MapGet(BasicScreenRoute, BasicScreen).AllowAnonymous().ExcludeFromDescription().WithMetadata(SkipAccessClaimsMetadata.Instance)
            .WithMetadata(DisplayAccessMetadata.Instance).CacheOutput(PublicOutputCache.Displays);
        endpoints.MapGet(BasicScreenPageRoute, BasicScreenPage).AllowAnonymous().ExcludeFromDescription()
            .WithMetadata(SkipAccessClaimsMetadata.Instance, DisplayAccessMetadata.Instance).CacheOutput(PublicOutputCache.Displays);
        endpoints.MapGet(LegacyScreenRoute, (string slug, HttpContext http) => Moved(http, DisplayScreenPaths.Screen(slug)))
            .AllowAnonymous().ExcludeFromDescription().WithMetadata(SkipAccessClaimsMetadata.Instance);
        endpoints.MapGet(LegacyBasicScreenRoute, (string slug, HttpContext http) => Moved(http, DisplayScreenPaths.Basic(slug)))
            .AllowAnonymous().ExcludeFromDescription().WithMetadata(SkipAccessClaimsMetadata.Instance);
        endpoints.MapGet(LegacyBasicScreenPageRoute, (string slug, int page, HttpContext http) => Moved(http, DisplayScreenPaths.Basic(slug, Math.Max(0, page))))
            .AllowAnonymous().ExcludeFromDescription().WithMetadata(SkipAccessClaimsMetadata.Instance);
        var bff = endpoints.MapGroup("/bff/displays").AllowAnonymous().ExcludeFromDescription().WithMetadata(SkipAccessClaimsMetadata.Instance);
        bff.MapGet("/{slug}/content", Content).WithMetadata(DisplayAccessMetadata.Instance).CacheOutput(PublicOutputCache.Displays);
        bff.MapGet("/{slug}/frame", Frame).WithMetadata(DisplayAccessMetadata.Instance).CacheOutput(PublicOutputCache.Displays);
        bff.MapGet("/assets/{id:guid}", Asset).CacheOutput(PublicOutputCache.DisplayAssets);
    }

    /// <summary>
    /// A redirect (302) to the short address, keeping the query string; relative, so it works behind any host. Not
    /// permanent: TVs cache a 301, and a rollback to a release without the short routes would strand them.
    /// </summary>
    private static IResult Moved(HttpContext http, string path)
    {
        http.Response.Headers[MarkerHeader] = "1";
        return Results.Redirect(path + http.Request.QueryString);
    }

    private static Task<IResult> Screen(string slug, HttpContext http, DisplayContentReader reader, CancellationToken ct) =>
        ScreenDocument(slug, null, http, reader, ct);

    private static Task<IResult> BasicScreen(string slug, HttpContext http, DisplayContentReader reader, CancellationToken ct) =>
        ScreenDocument(slug, 0, http, reader, ct);

    private static Task<IResult> BasicScreenPage(string slug, int page, HttpContext http, DisplayContentReader reader, CancellationToken ct) =>
        ScreenDocument(slug, page, http, reader, ct);

    /// <summary>The screen document; with <paramref name="basicPage"/> the no-JavaScript screen at that page.</summary>
    private static async Task<IResult> ScreenDocument(string slug, int? basicPage, HttpContext http, DisplayContentReader reader, CancellationToken ct)
    {
        DocumentHeaders(http);
        // Pages 0-19, as the frame route accepts.
        if (basicPage is < 0 or >= DisplayLimits.MaximumPages) return Problem(400, DisplayErrorCodes.Invalid);
        // 404 and 503 pages on a basic screen refresh back to the basic screen (page 0).
        var retryUrl = basicPage is null ? null : BasicUrl(slug, 0, ScreenKey(http));
        var lastGood = http.RequestServices.GetService<DisplayLastGoodContent>();
        var fromLastGood = false;
        DisplayContentReader.ContentResult result;
        try { result = await reader.ReadContentAsync(slug, null, ct); }
        // Any failure, not only a dependency's: a public screen always falls back to its last good view.
        catch (Exception e) when (!http.RequestAborted.IsCancellationRequested && lastGood?.Get(slug) is { } stale)
        {
            // Public screens show stale data rather than an unavailable page; the next refresh tries Displays again.
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(DisplayScreenEndpoints))
                .LogWarning(e, "Displays read for screen {Slug} failed; rendering its last good content.", slug);
            result = new(DisplayContentReader.Outcome.Ok, null, [], stale);
            fromLastGood = true;
        }
        catch (Exception e) when (!http.RequestAborted.IsCancellationRequested)
        {
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(DisplayScreenEndpoints))
                .LogWarning(e, "Displays read for screen {Slug} failed and no last good content is kept; rendering the retry page.", slug);
            return await UnavailablePage(http, retryUrl);
        }
        if (result.Outcome != DisplayContentReader.Outcome.Ok || result.Content is not { } content)
        {
            if (result.Outcome == DisplayContentReader.Outcome.NotFound) lastGood?.Forget(slug);
            return await NotFoundPage(http, retryUrl);
        }
        if (!fromLastGood) lastGood?.Store(content);
        // Info screens off at the facility: a plain VeloTime page that checks back, so the TV recovers by itself.
        if (content.IsInactive)
            return await Html(http, StatusCodes.Status402PaymentRequired, await Render<DisplayScreenMessage>(http, new()
            {
                [nameof(DisplayScreenMessage.Language)] = content.Language,
                [nameof(DisplayScreenMessage.Inactive)] = true,
                [nameof(DisplayScreenMessage.RetrySeconds)] = Math.Max(InactiveRetrySeconds, content.RefreshSeconds),
                [nameof(DisplayScreenMessage.RefreshUrl)] = retryUrl
            }));
        var html = await Render<DisplayScreen>(http, basicPage is { } index
            ? new()
            {
                [nameof(DisplayScreen.Content)] = content,
                [nameof(DisplayScreen.Basic)] = BasicScreenFor(content, index,
                    (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow(), ScreenKey(http))
            }
            : new()
            {
                [nameof(DisplayScreen.Content)] = content,
                [nameof(DisplayScreen.Key)] = ScreenKey(http),
                [nameof(DisplayScreen.FrameETag)] = FrameETag(result.ETag, 0)
            });
        return await Html(http, StatusCodes.Status200OK, "<!DOCTYPE html>\n" + html);
    }

    /// <summary>
    /// The basic screen for a requested page: the page wraps around the page count; the meta refresh moves to the
    /// next page after this page's duration when there are several pages, else reloads after the refresh interval.
    /// </summary>
    internal static DisplayScreen.BasicScreen BasicScreenFor(DisplayContentDTO content, int requested, DateTimeOffset now, string? key = null)
    {
        var pages = (content.Pages ?? []).OrderBy(p => p.Order).ToArray();
        var index = pages.Length == 0 ? 0 : requested % pages.Length;
        var seconds = pages.Length > 1 ? pages[index].DurationSeconds : content.RefreshSeconds;
        var next = pages.Length == 0 ? 0 : (index + 1) % pages.Length;
        return new(index, Math.Max(1, seconds), BasicUrl(content.Slug, next, key), now);
    }

    /// <summary>A short relative path (old kiosk browsers), the slug percent-encoded: <c>/d/{slug}/b</c> for
    /// page 0, else <c>/d/{slug}/b/{page}</c>.</summary>
    internal static string BasicUrl(string slug, int page, string? key = null) => DisplayScreenPaths.Basic(slug, page, key);

    /// <summary>The key of the secret link this request came through, carried on to the screen's next requests.</summary>
    private static string? ScreenKey(HttpContext http) =>
        http.Request.Query[DisplayNetworks.KeyParameter].ToString() is var key && DisplayNetworks.IsKey(key) ? key : null;

    private static void DocumentHeaders(HttpContext http)
    {
        NoSniff(http);
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers.ContentSecurityPolicy = ScreenSecurityPolicy;
        // The address may hold the facility's secret key.
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers[MarkerHeader] = "1";
    }

    /// <summary>The answer to a viewer the facility's access rule keeps out: a page that checks back, or a problem for data.</summary>
    internal static async Task<IResult> Restricted(HttpContext http, string slug)
    {
        if (!IsDocument(http)) return Refused(http, StatusCodes.Status403Forbidden, DisplayErrorCodes.Restricted);
        DocumentHeaders(http);
        http.Response.Headers.CacheControl = "no-store";
        return await Html(http, StatusCodes.Status403Forbidden, await Render<DisplayScreenMessage>(http, new()
        {
            [nameof(DisplayScreenMessage.Language)] = BrowserLanguage(http),
            [nameof(DisplayScreenMessage.Restricted)] = true,
            // What the facility's admin adds; not shown when VeloTime does not see the viewer's own address.
            [nameof(DisplayScreenMessage.Address)] = PublicClientAddress(http),
            [nameof(DisplayScreenMessage.RetrySeconds)] = RestrictedRetrySeconds,
            [nameof(DisplayScreenMessage.RefreshUrl)] = MessageUrl(http, slug)
        }));
    }

    /// <summary>The answer for a slug that no screen can have.</summary>
    internal static async Task<IResult> NotFound(HttpContext http, string slug)
    {
        if (!IsDocument(http)) return Refused(http, StatusCodes.Status404NotFound, DisplayErrorCodes.NotFound);
        DocumentHeaders(http);
        return await NotFoundPage(http, MessageUrl(http, slug));
    }

    /// <summary>The answer while it is unknown who may open the screen.</summary>
    internal static async Task<IResult> Unavailable(HttpContext http, string slug)
    {
        if (!IsDocument(http)) return Refused(http, StatusCodes.Status503ServiceUnavailable, DisplayErrorCodes.DependencyUnavailable);
        DocumentHeaders(http);
        return await UnavailablePage(http, MessageUrl(http, slug));
    }

    private static IResult Refused(HttpContext http, int status, string code)
    {
        NoSniff(http);
        http.Response.Headers.CacheControl = "no-store";
        return Problem(status, code);
    }

    /// <summary>The viewer's address on the internet; null when only a private one arrives, as behind a load balancer that hides it.</summary>
    internal static string? PublicClientAddress(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } address && !DisplayNetworks.IsPrivate(address) ? DisplayNetworks.Canonical(address).ToString() : null;

    private static bool IsDocument(HttpContext http) => http.Request.Path.StartsWithSegments("/d");

    /// <summary>Basic screens refresh back to their first page; the script screen reloads its own address (null).</summary>
    private static string? MessageUrl(HttpContext http, string slug) =>
        http.Request.Path.StartsWithSegments(DisplayScreenPaths.Basic(slug)) ? BasicUrl(slug, 0, ScreenKey(http)) : null;

    private static async Task<IResult> UnavailablePage(HttpContext http, string? refreshUrl) =>
        await Html(http, StatusCodes.Status503ServiceUnavailable, await Render<DisplayScreenMessage>(http, new()
        {
            [nameof(DisplayScreenMessage.Language)] = BrowserLanguage(http),
            [nameof(DisplayScreenMessage.Unavailable)] = true,
            [nameof(DisplayScreenMessage.RetrySeconds)] = UnavailableRetrySeconds,
            [nameof(DisplayScreenMessage.RefreshUrl)] = refreshUrl
        }));

    private static async Task<IResult> Content(string slug, HttpContext http, DisplayContentReader reader, CancellationToken ct)
    {
        NoSniff(http);
        http.Response.Headers.CacheControl = "no-cache";
        DisplayContentReader.ContentResult result;
        try { result = await reader.ReadContentAsync(slug, UpstreamIfNoneMatch(http, http.Request.Headers.IfNoneMatch), ct); }
        catch (Exception e) when (Dependency(e, http)) { return Problem(503, DisplayErrorCodes.DependencyUnavailable); }
        if (result.ETag is not null) http.Response.Headers.ETag = result.ETag;
        return result.Outcome switch
        {
            DisplayContentReader.Outcome.NotModified => Results.StatusCode(StatusCodes.Status304NotModified),
            DisplayContentReader.Outcome.NotFound => Problem(404, DisplayErrorCodes.NotFound),
            _ => Results.Bytes(result.Body, "application/json; charset=utf-8")
        };
    }

    private static async Task<IResult> Frame(string slug, int? page, HttpContext http, DisplayContentReader reader, CancellationToken ct)
    {
        NoSniff(http);
        http.Response.Headers.CacheControl = "no-cache";
        var index = page ?? 0;
        if (index is < 0 or >= DisplayLimits.MaximumPages) return Problem(400, DisplayErrorCodes.Invalid);
        // Our tag embeds the content tag: ask upstream conditionally only for the same page and build.
        var upstreamTag = UpstreamIfNoneMatch(http, ContentTagFor(http.Request.Headers.IfNoneMatch, index));
        DisplayContentReader.ContentResult result;
        try { result = await reader.ReadContentAsync(slug, upstreamTag, ct); }
        catch (Exception e) when (Dependency(e, http)) { return Problem(503, DisplayErrorCodes.DependencyUnavailable); }
        if (result.Outcome == DisplayContentReader.Outcome.NotFound) return Problem(404, DisplayErrorCodes.NotFound);
        if (FrameETag(result.ETag, index) is { } etag) http.Response.Headers.ETag = etag;
        if (result.Outcome == DisplayContentReader.Outcome.NotModified)
            return Results.StatusCode(StatusCodes.Status304NotModified);
        var content = result.Content!;
        // Running screens poll frames: keep their content for a screen document reloaded during an outage.
        http.RequestServices.GetService<DisplayLastGoodContent>()?.Store(content);
        // A running screen whose facility was switched off reloads (display.js does so on this 402) onto the inactive page.
        if (content.IsInactive) return Problem(StatusCodes.Status402PaymentRequired, DisplayErrorCodes.FacilityInactive);
        http.Response.Headers[VersionHeader] = content.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var html = await Render<DisplayFrame>(http, new()
        {
            [nameof(DisplayFrame.Content)] = content,
            [nameof(DisplayFrame.PageIndex)] = index
        });
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static async Task Asset(Guid id, HttpContext http, DisplayContentReader reader, CancellationToken ct)
    {
        NoSniff(http);
        http.Response.Headers.ContentSecurityPolicy = AssetSecurityPolicy;
        DisplayContentReader.AssetResult result;
        try { result = await reader.ReadAssetAsync(id, UpstreamIfNoneMatch(http, http.Request.Headers.IfNoneMatch), ct); }
        catch (Exception e) when (Dependency(e, http))
        {
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            http.Response.Headers.CacheControl = "no-store";
            return;
        }
        using (result)
        {
            var upstream = result.Response;
            if (result.Outcome == DisplayContentReader.Outcome.NotFound)
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                http.Response.Headers.CacheControl = "no-cache";
                return;
            }
            if (upstream.Headers.ETag is { } etag) http.Response.Headers.ETag = etag.ToString();
            http.Response.Headers.CacheControl = upstream.Headers.CacheControl?.ToString() ?? "public, max-age=31536000, immutable";
            if (result.Outcome == DisplayContentReader.Outcome.NotModified)
            {
                http.Response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }
            var type = upstream.Content.Headers.ContentType?.MediaType;
            if (type is null || !DisplayContentTypes.All.Contains(type))
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.Remove("ETag");
                return;
            }
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = type;
            if (upstream.Content.Headers.ContentLength is { } length) http.Response.ContentLength = length;
            await upstream.Content.CopyToAsync(http.Response.Body, ct);
        }
    }

    /// <summary>
    /// <c>"{content tag}.{page}.{build}"</c>: changes when the content (configuration, data), the page or the WebUI
    /// build changes. Null when upstream sent no tag.
    /// </summary>
    internal static string? FrameETag(string? contentETag, int page) =>
        Inner(contentETag) is { } inner ? $"\"{inner}.{page}.{Build}\"" : null;

    /// <summary>The upstream content tag inside a frame tag from If-None-Match, when page and build match.</summary>
    internal static string? ContentTagFor(StringValues ifNoneMatch, int page)
    {
        foreach (var header in ifNoneMatch)
            foreach (var candidate in (header ?? "").Split(','))
            {
                var parts = (Inner(candidate) ?? "").Split('.');
                if (parts is [var content, var p, var build] && content.Length > 0 && p == page.ToString(System.Globalization.CultureInfo.InvariantCulture) && build == Build)
                    return $"\"{content}\"";
            }
        return null;
    }

    private static string? Inner(string? tag)
    {
        var value = tag?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.StartsWith("W/", StringComparison.Ordinal)) value = value[2..];
        value = value.Trim('"');
        return value.Length == 0 || value.Any(c => c is '"' or ',' or ' ' || char.IsControl(c)) ? null : value;
    }

    private static async Task<IResult> NotFoundPage(HttpContext http, string? refreshUrl) =>
        await Html(http, StatusCodes.Status404NotFound, await Render<DisplayScreenMessage>(http, new()
        {
            [nameof(DisplayScreenMessage.Language)] = BrowserLanguage(http),
            // A kiosk left on a disabled screen picks it up again once it is re-enabled.
            [nameof(DisplayScreenMessage.RetrySeconds)] = NotFoundRetrySeconds,
            [nameof(DisplayScreenMessage.RefreshUrl)] = refreshUrl
        }));

    private static Task<IResult> Html(HttpContext http, int status, string html)
    {
        if (!html.StartsWith("<!DOCTYPE", StringComparison.Ordinal)) html = "<!DOCTYPE html>\n" + html;
        return Task.FromResult(Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status));
    }

    internal static async Task<string> Render<T>(HttpContext http, Dictionary<string, object?> parameters) where T : IComponent
    {
        await using var renderer = new HtmlRenderer(http.RequestServices, http.RequestServices.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    /// <summary>Not-found and outage pages follow the browser's language; the resolved request culture is not used,
    /// since it may read the profile of a signed-in visitor.</summary>
    private static DisplayLanguage BrowserLanguage(HttpContext http)
    {
        var best = http.Request.GetTypedHeaders().AcceptLanguage
            .Where(value => value.Quality is null or > 0).OrderByDescending(value => value.Quality ?? 1)
            .Select(value => Localization.CultureResolver.Normalize(value.Value.Value)).FirstOrDefault(value => value is not null);
        return best == "nb-NO" ? DisplayLanguage.NorwegianBokmal : DisplayLanguage.English;
    }

    private static bool Dependency(Exception e, HttpContext http) =>
        // ExecutionRejectedException: the client's resilience timeout (TimeoutRejectedException).
        e is HttpRequestException or TimeoutException or System.Text.Json.JsonException or Polly.ExecutionRejectedException ||
        (e is OperationCanceledException && !http.RequestAborted.IsCancellationRequested);

    /// <summary>
    /// The conditional tag to send upstream: none when the output cache stores this response, since it keeps only
    /// 200s and kiosks all send If-None-Match. The output cache answers their later requests with 304 itself.
    /// </summary>
    private static string? UpstreamIfNoneMatch(HttpContext http, string? tag) =>
        PublicOutputCache.StoresResponse(http) ? null : tag;

    private static void NoSniff(HttpContext http) => http.Response.Headers.XContentTypeOptions = "nosniff";

    private static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}
