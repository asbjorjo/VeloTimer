using Microsoft.AspNetCore.Mvc;
using VeloTime.Module.Access.Interface;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

internal static class AdminLookupEndpoints
{
    internal static void MapAdminLookupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var lookups = endpoints.MapGroup("/admin/lookups").RequireAuthorization(AccessPolicies.References);
        lookups.MapGet("/transponders", async ([FromServices] IAdminLookupService service, HttpContext http, CancellationToken cancellationToken,
            string search = "", int page = 0) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.SearchTranspondersAsync(search, page, cancellationToken));
        });
        lookups.MapPost("/transponders/resolve", async (IReadOnlyList<Guid> ids, [FromServices] IAdminLookupService service, HttpContext http,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ResolveTranspondersAsync(ids, cancellationToken));
        });
        lookups.MapPost("/users/resolve", async (IReadOnlyList<Guid> ids, [FromServices] IAdminLookupService service, HttpContext http,
            CancellationToken cancellationToken) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.ResolveUserNamesAsync(ids, cancellationToken));
        });
    }
}
