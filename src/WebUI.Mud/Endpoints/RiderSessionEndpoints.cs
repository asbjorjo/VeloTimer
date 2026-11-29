using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>BFF routes for the signed-in rider's own sessions; the Statistics API scopes every call to the token's user.</summary>
internal static class RiderSessionEndpoints
{
    internal static void MapRiderSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/me").RequireAuthorization();
        me.MapGet("/sessions", async (HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] IRiderSessionService sessions, CancellationToken cancellationToken,
            Guid? facilityId = null, DateTimeOffset? from = null, DateTimeOffset? to = null, int offset = 0, int pageSize = RiderSessionRoutes.PageSize) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (offset < 0 || pageSize is < 1 or > 100 || facilityId == Guid.Empty || (from.HasValue && to.HasValue && from >= to))
                return Results.Problem(statusCode: 400, detail: "Use a nonnegative offset, a page size of 1-100, a nonempty facility ID and from before to.");
            return Results.Ok(await sessions.ListAsync(facilityId, from, to, offset, pageSize, cancellationToken));
        });
        me.MapGet("/sessions/{id:guid}", async (Guid id, HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await sessions.GetAsync(id, cancellationToken) is { } session ? Results.Ok(session) : Results.NotFound();
        });
        me.MapGet("/sessions/{id:guid}/entries", async (Guid id, HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] IRiderSessionService sessions,
            CancellationToken cancellationToken, Guid? statisticsItemId = null) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await sessions.GetEntriesAsync(id, statisticsItemId, cancellationToken));
        });
        me.MapGet("/sessions/{id:guid}/samples", async (Guid id, HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await sessions.GetSamplesAsync(id, cancellationToken));
        });
        me.MapGet("/session-items", async (HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new RiderSessionItemsDTO(await sessions.GetSelectedItemsAsync(cancellationToken)));
        });
        me.MapPut("/session-items", async (RiderSessionItemsDTO request, [Microsoft.AspNetCore.Mvc.FromServices] IRiderSessionService sessions, CancellationToken cancellationToken) =>
            Results.Ok(new RiderSessionItemsDTO(await sessions.SaveSelectedItemsAsync(request.StatisticsItemIds ?? [], cancellationToken))));
    }
}
