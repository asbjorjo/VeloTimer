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
/// <c>Access.Admin</c> policy (the Access API checks each object) and serves grants (direct, to a user picked from <c>/users</c>), invites and the audit list; <c>/api/access</c> serves any signed-in user their
/// snapshot, own grants, invites to accept, and their coaches, coach invites and coach history (<c>/me/coaches</c>, <c>/me/coach-invites</c>, <c>/me/coach-history</c>). Cookie-authenticated, antiforgery on writes, never cached.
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
            Policy = AccessPolicies.Access
        }).ExcludeFromDescription();
        admin.AddEndpointFilter(Guard);
        admin.MapGet("/grants", (string? objectType, Guid? objectId, bool? includeRevoked, IAccessAdministrationService service, CancellationToken ct) =>
            service.ListGrantsAsync(objectType ?? AccessObjectTypes.Platform, objectId, includeRevoked == true, ct));
        admin.MapPost("/grants", async (GrantAccessRequest body, IAccessAdministrationService service, CancellationToken ct) =>
        {
            var created = await service.GrantAsync(body, ct);
            return Results.Created($"{AdminRoot}/grants/{created.Grant.Id}", created);
        });
        // A platform admin coaching a rider without an invite (testing); Access refuses everyone else.
        admin.MapPost("/coached-riders", async (CoachRiderRequest body, IAccessAdministrationService service, CancellationToken ct) =>
        {
            var created = await service.CoachRiderAsync(body, ct);
            return Results.Created($"{UserRoot}/grants/{created.Id}", created);
        });
        // People to grant to: names only, never emails (the service checks Access.Admin again for server rendering).
        admin.MapGet("/users", (string? query, int? offset, IAccessAdministrationService service, CancellationToken ct) =>
            service.SearchUsersAsync(query ?? "", offset ?? 0, ct));
        admin.MapGet("/audit", (string? objectType, Guid? objectId, IAccessAdministrationService service, CancellationToken ct) =>
            service.ListAuditAsync(objectType ?? AccessObjectTypes.Platform, objectId, ct));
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
        // Coach access on the caller's own rider object (phase 3). Access lets only the rider manage these.
        user.MapGet("/me/coaches", (IAccessAdministrationService service, CancellationToken ct) => service.MyCoachesAsync(ct));
        // Adds an existing account as the caller's coach by exact email (the coach does not need to accept).
        user.MapPost("/me/coaches", async (AddCoachByEmailRequest body, IAccessAdministrationService service, CancellationToken ct) =>
        {
            var created = await service.AddCoachByEmailAsync(body, ct);
            return Results.Created($"{UserRoot}/me/coaches/{created.Id}", created);
        });
        user.MapDelete("/me/coaches/{id:guid}", async (Guid id, IAccessAdministrationService service, CancellationToken ct) =>
        {
            await service.RevokeCoachAsync(id, ct);
            return Results.NoContent();
        });
        user.MapGet("/me/coach-invites", (IAccessAdministrationService service, CancellationToken ct) => service.MyCoachInvitesAsync(ct));
        user.MapPost("/me/coach-invites", async (CreateCoachInviteRequest? body, IAccessAdministrationService service, CancellationToken ct) =>
        {
            var created = await service.CreateCoachInviteAsync(body ?? new(), ct);
            return Results.Created($"{UserRoot}/me/coach-invites/{created.Invite.Id}", created);
        });
        user.MapDelete("/me/coach-invites/{id:guid}", async (Guid id, IAccessAdministrationService service, CancellationToken ct) =>
        {
            await service.RevokeCoachInviteAsync(id, ct);
            return Results.NoContent();
        });
        // The history of the caller's own rider object only; the object never comes from the request.
        user.MapGet("/me/coach-history", (IAccessAdministrationService service, CancellationToken ct) => service.MyCoachHistoryAsync(ct));
        // Personal access tokens: always the caller's own (the Access API keys them to the token's user).
        user.MapGet("/me/tokens", (IAccessAdministrationService service, CancellationToken ct) => service.MyTokensAsync(ct));
        user.MapPost("/me/tokens", async (CreatePersonalTokenRequest body, IAccessAdministrationService service, CancellationToken ct) =>
        {
            var created = await service.CreateTokenAsync(body, ct);
            return Results.Created($"{UserRoot}/me/tokens/{created.Token.Id}", created);
        });
        user.MapDelete("/me/tokens/{id:guid}", async (Guid id, IAccessAdministrationService service, CancellationToken ct) =>
        {
            await service.RevokeTokenAsync(id, ct);
            return Results.NoContent();
        });
        user.MapPost("/invites/preview", (AccessInviteTokenRequest body, IAccessAdministrationService service, CancellationToken ct) =>
            service.PreviewInviteAsync(body.Token, ct));
        user.MapPost("/invites/accept", (AccessInviteTokenRequest body, IAccessAdministrationService service, CancellationToken ct) =>
            service.AcceptInviteAsync(body.Token, ct));
    }

    internal static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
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
