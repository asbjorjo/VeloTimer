using System.Net;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using VeloTime.Module.Displays.Interface;
using VeloTime.WebUI.Mud.Access;
using VeloTime.WebUI.Mud.Displays;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// The public facility live stream for browsers (info screen track maps): the Statistics API's events, relayed through
/// <see cref="FacilityLiveRelay"/>. It shows riders by name with exact times, so it is for signed-in users and for info
/// screens: a screen names itself in <c>screen</c> (its slug) and passes the facility's access rule, with its secret key
/// in <c>k</c> when it has one. The gateway route
/// <c>/bff/facilities</c> has no request timeout (charts/velotime/charts/webui/values.yaml).
/// </summary>
internal static class FacilityLiveEndpoints
{
    internal const string Route = "/bff/facilities/{facilityId:guid}/live";

    internal static void MapFacilityLiveEndpoints(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(Route, Stream).AllowAnonymous().ExcludeFromDescription().WithMetadata(SkipAccessClaimsMetadata.Instance);

    private static async Task<IResult> Stream(Guid facilityId, HttpContext http, FacilityLiveRelay relay, IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.User.Identity?.IsAuthenticated != true)
        {
            try
            {
                // The browser takes 403 as "no live times here" and asks again after a minute.
                if (!await IsScreenAsync(http, facilityId, cancellationToken)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(FacilityLiveEndpoints))
                    .LogWarning(exception, "Reading who may open an info screen failed and no earlier rule is known; its live stream is refused.");
                http.Response.Headers.RetryAfter = "30";
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
        FacilityLiveSubscription viewer;
        // The forwarded headers middleware has put the client's own address here, where the gateway sees it.
        var address = DisplayNetworks.Canonical(http.Connection.RemoteIpAddress ?? IPAddress.None);
        try { viewer = await relay.OpenAsync(facilityId, address, cancellationToken); }
        catch (HttpRequestException exception) when (exception.StatusCode is { } status)
        {
            if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable) http.Response.Headers.RetryAfter = "30";
            return Results.StatusCode((int)status);
        }
        // Leaves the feed even when the response never starts.
        http.Response.RegisterForDispose(viewer);
        http.Response.Headers["X-Accel-Buffering"] = "no";
        return TypedResults.ServerSentEvents(Relay(viewer, lifetime.ApplicationStopping, cancellationToken));
    }

    /// <summary>Whether the viewer names an info screen of this facility that they may open.</summary>
    private static async Task<bool> IsScreenAsync(HttpContext http, Guid facilityId, CancellationToken cancellationToken)
    {
        var slug = http.Request.Query["screen"].ToString();
        return await http.RequestServices.GetRequiredService<DisplayAccessRules>().GetAsync(slug, cancellationToken) is { } rule
            && rule.FacilityId == facilityId
            && DisplayAccessRules.Allows(rule, http.Connection.RemoteIpAddress, http.Request.Query[DisplayNetworks.KeyParameter]);
    }

    private static async IAsyncEnumerable<SseItem<string>> Relay(FacilityLiveSubscription viewer, CancellationToken stopping,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var leaving = viewer;
        // A stopping replica ends its streams, so a deployment does not wait for screens that stay on for weeks.
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stopping, cancellationToken);
        while (true)
        {
            try { if (!await viewer.Events.WaitToReadAsync(either.Token)) yield break; }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { yield break; }
            while (viewer.Events.TryRead(out var item)) yield return new(item.Data, item.EventType);
        }
    }
}
