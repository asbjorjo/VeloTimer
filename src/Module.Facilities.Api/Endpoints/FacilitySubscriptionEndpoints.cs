using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Common;
using VeloTime.Module.Facilities.Interface.Data;
using VeloTime.Module.Facilities.Service;

namespace VeloTime.Module.Facilities.Api.Endpoints;

/// <summary>Manual facility subscriptions (docs/facility-subscription-plan.md, api/facility-subscription-contract.md).</summary>
internal static class FacilitySubscriptionEndpoints
{
    internal static void MapFacilitySubscriptionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Every reader of facility data (Statistics, Displays, the WebUI) caches this snapshot; it lists only ids and features.
        endpoints.MapGet("subscriptions", GetVisibility).WithName("GetFacilityVisibility").AllowAnonymous();
        endpoints.MapGet("facility/{id:guid}/subscription", Get).WithName("GetFacilitySubscription")
            .RequireAuthorization(AccessPolicies.Facilities);
        endpoints.MapPut("facility/{id:guid}/subscription/{feature}", Set).WithName("SetFacilitySubscription")
            .RequireAuthorization(AccessPolicies.FacilitySubscriptions);
    }

    private static async Task<Ok<FacilityVisibilitySnapshot>> GetVisibility(FacilitySubscriptionService subscriptions,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await subscriptions.VisibilityAsync(cancellationToken));

    private static async Task<Results<Ok<FacilitySubscriptionDTO>, NotFound, ProblemHttpResult>> Get(Guid id,
        FacilitySubscriptionService subscriptions, ClaimsPrincipal user, IAccessSnapshotResolver access, CancellationToken cancellationToken)
    {
        if (!await FacilityAccess.ManagesAsync(user, access, id, cancellationToken))
            return FacilityAccess.Forbidden("Reading a facility's subscription needs facility.manage on it.");
        return await subscriptions.GetAsync(id, cancellationToken) is { } subscription ? TypedResults.Ok(subscription) : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<FacilitySubscriptionDTO>, NotFound, ProblemHttpResult>> Set(Guid id, string feature,
        SetFacilitySubscriptionRequest request, FacilitySubscriptionService subscriptions, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var error = await subscriptions.SetAsync(id, feature, request, ChangedBy(user), cancellationToken);
        return error switch
        {
            FacilitySubscriptionChangeError.None => TypedResults.Ok((await subscriptions.GetAsync(id, cancellationToken))!),
            FacilitySubscriptionChangeError.FacilityNotFound => TypedResults.NotFound(),
            FacilitySubscriptionChangeError.UnknownFeature => Problem(400, "unknown_feature", "The feature must be website or displays."),
            FacilitySubscriptionChangeError.WebsiteRequired => Problem(409, "website_required", "Info screens need Website switched on first."),
            FacilitySubscriptionChangeError.ValidUntilInPast => Problem(400, "valid_until_in_past", "The end date must be in the future."),
            FacilitySubscriptionChangeError.NoteTooLong => Problem(400, "note_too_long", "The note is longer than 500 characters."),
            _ => Problem(409, "version_conflict", "Someone else changed this subscription. Reload and try again."),
        };
    }

    private static ProblemHttpResult Problem(int status, string code, string detail) =>
        TypedResults.Problem(detail: detail, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>A readable name for the history, falling back to the user id.</summary>
    private static string ChangedBy(ClaimsPrincipal user)
    {
        var name = user.FindFirstValue("name") ?? user.FindFirstValue("preferred_username") ?? user.Identity?.Name;
        var value = !string.IsNullOrWhiteSpace(name) ? name : AdministrationAuthorization.UserId(user)?.ToString("D") ?? "unknown";
        return value.Length > 200 ? value[..200] : value;
    }
}
