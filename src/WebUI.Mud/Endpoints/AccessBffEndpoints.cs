using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Common;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// Access management for WebAssembly rendering (docs/access-control-plan.md): <c>/api/admin/access</c> needs the
/// <c>Access.Admin</c> policy (the Access API checks each object); <c>/api/access</c> serves any signed-in user their
/// snapshot, own grants and invites to accept. Cookie-authenticated, antiforgery on writes, never cached.
/// </summary>
internal static class AccessBffEndpoints
{
    internal const string AdminRoot = "/api/admin/access";
    internal const string UserRoot = "/api/access";

    internal static void MapAccessBffEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup(AdminRoot).RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme,
            Policy = AdministrationAuthorization.AccessPolicy
        }).ExcludeFromDescription();
        admin.AddEndpointFilter(Guard);
        admin.MapGet("/grants", (string? objectType, Guid? objectId, bool? includeRevoked, IAccessAdministrationService service, CancellationToken ct) =>
            service.ListGrantsAsync(objectType ?? AccessObjectTypes.Platform, objectId, includeRevoked == true, ct));
        admin.MapPost("/grants", async (GrantAccessByEmailRequest body, IAccessAdministrationService service, CancellationToken ct) =>
        {
            var created = await service.GrantByEmailAsync(body, ct);
            return Results.Created($"{AdminRoot}/grants/{created.Grant.Id}", created);
        });
        admin.MapGet("/invites", (string? objectType, Guid? objectId, IAccessAdministrationService service, CancellationToken ct) =>
            service.ListInvitesAsync(objectType ?? AccessObjectTypes.Platform, objectId, ct));
        admin.MapPost("/invites", async (CreateAccessInviteRequest body, IAccessAdministrationService service, CancellationToken ct) =>
        {
            var created = await service.CreateInviteAsync(body, ct);
            return Results.Created($"{AdminRoot}/invites/{created.Invite.Id}", created);
        });
        admin.MapDelete("/invites/{id:guid}", async (Guid id, IAccessAdministrationService service, CancellationToken ct) =>
        {
            await service.RevokeInviteAsync(id, ct);
            return Results.NoContent();
        });

        var user = endpoints.MapGroup(UserRoot).RequireAuthorization(new AuthorizeAttribute
        {
            AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme
        }).ExcludeFromDescription();
        user.AddEndpointFilter(Guard);
        user.MapGet("/me", async (HttpContext http, IAccessSnapshotResolver resolver, CancellationToken ct) =>
            await resolver.GetAsync(http.User, ct));
        user.MapGet("/me/grants", (IAccessAdministrationService service, CancellationToken ct) => service.MyGrantsAsync(ct));
        // Holders may drop their own grants; managers revoke others'. The Access API decides which applies.
        user.MapDelete("/grants/{id:guid}", async (Guid id, IAccessAdministrationService service, CancellationToken ct) =>
        {
            await service.RevokeGrantAsync(id, ct);
            return Results.NoContent();
        });
        user.MapPost("/invites/preview", (AccessInviteTokenRequest body, IAccessAdministrationService service, CancellationToken ct) =>
            service.PreviewInviteAsync(body.Token, ct));
        user.MapPost("/invites/accept", (AccessInviteTokenRequest body, IAccessAdministrationService service, CancellationToken ct) =>
            service.AcceptInviteAsync(body.Token, ct));
    }

    private static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            if (!HttpMethods.IsGet(http.Request.Method))
                await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            return await next(context);
        }
        catch (AntiforgeryValidationException) { return Problem(400, AccessUiCodes.RequestFailed); }
        catch (AccessUiException e) { return Problem(e.Status, e.Code); }
        catch (Exception e) when (e is HttpRequestException or TimeoutException) { return Problem(503, AccessUiCodes.RequestFailed); }
        catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested) { return Problem(503, AccessUiCodes.RequestFailed); }
    }

    private static IResult Problem(int status, string code) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });
}
