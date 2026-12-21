using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Interface.Data;
using VeloTime.Module.Access.Service;
using VeloTime.Module.Common;

namespace VeloTime.Module.Access.Api.Endpoints;

public static class AccessEndpoints
{
    public static void MapAccessEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("").WithTags("Access").AddEndpointFilter(Problems).RequireAuthorization()
            .ProducesProblem(401).ProducesProblem(403);

        api.MapGet(AccessRoutes.MySnapshot, MySnapshot).WithName("GetMyAccessSnapshot")
            .WithSummary("The caller's grant-based permissions; services merge the token's realm roles themselves")
            .AllowPersonalToken().AllowPersonalToken(PersonalTokenScopes.McpRead);
        api.MapGet(AccessRoutes.MyPersonalToken, MyPersonalToken).WithName("GetMyPersonalToken")
            .WithSummary("With a personal access token as the bearer: the token's id, owner, scopes and end. Services resolve presented tokens through it")
            .AllowPersonalToken(scope: null);
        api.MapGet(AccessRoutes.MyPersonalTokens, ListPersonalTokens).WithName("ListMyPersonalTokens")
            .WithSummary("The caller's personal access tokens, newest first, revoked ones included");
        api.MapPost(AccessRoutes.MyPersonalTokens, CreatePersonalToken).WithName("CreateMyPersonalToken")
            .WithSummary("Creates a personal access token for the caller; its value is returned only here")
            .ProducesProblem(400).ProducesProblem(409);
        api.MapDelete(AccessRoutes.MyPersonalTokenById, RevokePersonalToken).WithName("RevokeMyPersonalToken")
            .WithSummary("Revokes one of the caller's personal access tokens; it stops working at once").ProducesProblem(404);
        api.MapGet(AccessRoutes.Grants, ListGrants).WithName("ListAccessGrants")
            .WithSummary("Grants on one object (objectType, objectId), or the caller's own live grants with mine=true")
            .ProducesProblem(400);
        api.MapPost(AccessRoutes.Grants, CreateGrant).WithName("CreateAccessGrant")
            .WithSummary("Grants a role to a user id directly (managers of the object, the same callers who may invite)")
            .ProducesProblem(400).ProducesProblem(409);
        api.MapDelete(AccessRoutes.Grant, RevokeGrant).WithName("RevokeAccessGrant")
            .WithSummary("Revokes a grant; holders may drop their own").ProducesProblem(404).ProducesProblem(409);
        api.MapGet(AccessRoutes.Audit, ListAudit).WithName("ListAccessAudit")
            .WithSummary("Changes to the access on one object (objectType, objectId), newest first: grants made, revoked or left and invites created, revoked or accepted")
            .ProducesProblem(400);
        api.MapGet(AccessRoutes.Invites, ListInvites).WithName("ListAccessInvites").ProducesProblem(400);
        api.MapPost(AccessRoutes.Invites, CreateInvite).WithName("CreateAccessInvite")
            .WithSummary("Creates a single-use invite valid for seven days; the token is returned only here").ProducesProblem(400);
        api.MapDelete(AccessRoutes.Invite, RevokeInvite).WithName("RevokeAccessInvite").ProducesProblem(404);
        api.MapPost(AccessRoutes.InvitePreview, PreviewInvite).WithName("PreviewAccessInvite")
            .WithSummary("What an invite offers, for the invitee to confirm").ProducesProblem(404);
        api.MapPost(AccessRoutes.InviteAccept, AcceptInvite).WithName("AcceptAccessInvite")
            .WithSummary("Accepts an open invite as the caller").ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<AccessActor> ActorAsync(ClaimsPrincipal user, IAccessSnapshotResolver resolver, CancellationToken ct)
    {
        var id = AdministrationAuthorization.UserId(user)
                 ?? throw new AccessException(AccessProblemCodes.Forbidden, 403, "A user account is required.");
        // Access keeps the token's claim names (MapInboundClaims = false), so these are the raw OIDC claims.
        var name = new[] { user.FindFirstValue("name"), user.FindFirstValue("preferred_username") }
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        return new AccessActor(id, await resolver.GetAsync(user, ct), name);
    }

    private static async Task<Ok<AccessSnapshotDTO>> MySnapshot(ClaimsPrincipal user, AccessService service, CancellationToken ct)
    {
        var id = AdministrationAuthorization.UserId(user);
        return TypedResults.Ok(id is { } userId ? await service.SnapshotAsync(userId, ct) : AccessSnapshotDTO.Empty(Guid.Empty));
    }

    private static Results<Ok<PersonalTokenIdentityDTO>, ForbidHttpResult> MyPersonalToken(ClaimsPrincipal user) =>
        PersonalTokenAuthentication.Identity(user) is { } identity ? TypedResults.Ok(identity) : TypedResults.Forbid();

    private static Guid Owner(ClaimsPrincipal user) =>
        AdministrationAuthorization.UserId(user) ?? throw new AccessException(AccessProblemCodes.Forbidden, 403, "A user account is required.");

    private static async Task<Ok<IReadOnlyList<PersonalTokenDTO>>> ListPersonalTokens(ClaimsPrincipal user, PersonalTokenService tokens,
        CancellationToken ct) => TypedResults.Ok(await tokens.ListAsync(Owner(user), ct));

    private static async Task<Created<PersonalTokenCreatedDTO>> CreatePersonalToken(CreatePersonalTokenRequest request, ClaimsPrincipal user,
        PersonalTokenService tokens, CancellationToken ct)
    {
        var created = await tokens.CreateAsync(Owner(user), request, ct);
        return TypedResults.Created($"{AccessRoutes.MyPersonalTokens}/{created.Token.Id}", created);
    }

    private static async Task<Ok<PersonalTokenDTO>> RevokePersonalToken(Guid id, ClaimsPrincipal user, PersonalTokenService tokens,
        CancellationToken ct) => TypedResults.Ok(await tokens.RevokeAsync(Owner(user), id, ct));

    private static async Task<Ok<IReadOnlyList<AccessGrantDTO>>> ListGrants(ClaimsPrincipal user, IAccessSnapshotResolver resolver,
        AccessService service, CancellationToken ct, string? objectType = null, Guid? objectId = null, bool mine = false,
        bool includeRevoked = false)
    {
        var actor = await ActorAsync(user, resolver, ct);
        return TypedResults.Ok(mine
            ? await service.ListMyGrantsAsync(actor, ct)
            : await service.ListGrantsAsync(actor, objectType ?? AccessObjectTypes.Platform, objectId, includeRevoked, ct));
    }

    private static async Task<Created<AccessGrantDTO>> CreateGrant(CreateAccessGrantRequest request, ClaimsPrincipal user,
        IAccessSnapshotResolver resolver, AccessService service, CancellationToken ct)
    {
        var grant = await service.GrantAsync(await ActorAsync(user, resolver, ct), request, ct);
        return TypedResults.Created($"{AccessRoutes.Grants}/{grant.Id}", grant);
    }

    private static async Task<Ok<AccessGrantDTO>> RevokeGrant(Guid id, ClaimsPrincipal user, IAccessSnapshotResolver resolver,
        AccessService service, CancellationToken ct) =>
        TypedResults.Ok(await service.RevokeGrantAsync(await ActorAsync(user, resolver, ct), id, ct));

    private static async Task<Ok<IReadOnlyList<AccessAuditEventDTO>>> ListAudit(ClaimsPrincipal user, IAccessSnapshotResolver resolver,
        AccessService service, CancellationToken ct, string? objectType = null, Guid? objectId = null, int limit = AccessAuditLimits.DefaultLimit) =>
        TypedResults.Ok(await service.ListAuditAsync(await ActorAsync(user, resolver, ct), objectType ?? AccessObjectTypes.Platform, objectId, limit, ct));

    private static async Task<Ok<IReadOnlyList<AccessInviteDTO>>> ListInvites(ClaimsPrincipal user, IAccessSnapshotResolver resolver,
        AccessService service, CancellationToken ct, string? objectType = null, Guid? objectId = null) =>
        TypedResults.Ok(await service.ListInvitesAsync(await ActorAsync(user, resolver, ct), objectType ?? AccessObjectTypes.Platform, objectId, ct));

    private static async Task<Created<AccessInviteCreatedDTO>> CreateInvite(CreateAccessInviteRequest request, ClaimsPrincipal user,
        IAccessSnapshotResolver resolver, AccessService service, CancellationToken ct)
    {
        var created = await service.CreateInviteAsync(await ActorAsync(user, resolver, ct), request, ct);
        return TypedResults.Created($"{AccessRoutes.Invites}/{created.Invite.Id}", created);
    }

    private static async Task<Ok<AccessInviteDTO>> RevokeInvite(Guid id, ClaimsPrincipal user, IAccessSnapshotResolver resolver,
        AccessService service, CancellationToken ct) =>
        TypedResults.Ok(await service.RevokeInviteAsync(await ActorAsync(user, resolver, ct), id, ct));

    private static async Task<Ok<AccessInvitePreviewDTO>> PreviewInvite(AccessInviteTokenRequest request, AccessService service,
        CancellationToken ct) => TypedResults.Ok(await service.PreviewInviteAsync(request.Token, ct));

    private static async Task<Ok<AccessGrantDTO>> AcceptInvite(AccessInviteTokenRequest request, ClaimsPrincipal user,
        IAccessSnapshotResolver resolver, AccessService service, CancellationToken ct) =>
        TypedResults.Ok(await service.AcceptInviteAsync(await ActorAsync(user, resolver, ct), request.Token, ct));

    /// <summary>Maps <see cref="AccessException"/> to ProblemDetails with a stable <c>code</c>.</summary>
    private static async ValueTask<object?> Problems(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (AccessException e)
        {
            return TypedResults.Problem(statusCode: e.Status, title: e.Code, detail: e.Message,
                extensions: new Dictionary<string, object?> { ["code"] = e.Code });
        }
    }
}
