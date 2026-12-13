using VeloTime.WebUI.Mud.Access;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Endpoints;

/// <summary>
/// Answers the rider pages' old paths (<c>/sessions</c>, <c>/profile</c>, ...) with 308 to their place under
/// <c>/me</c>, query string kept, before Blazor routing (docs/rider-overview-plan.md "Redirects"). Kept indefinitely.
/// </summary>
internal static class LegacyRiderRouteEndpoints
{
    internal static void MapLegacyRiderRouteEndpoints(this IEndpointRouteBuilder endpoints)
    {
        foreach (var template in LegacyRiderRoutes.Templates)
        {
            endpoints.MapGet(template, (HttpContext http) =>
                    LegacyRiderRoutes.Resolve(http.Request.Path, http.Request.QueryString.Value) is { } target
                        ? Results.Redirect(http.Request.PathBase + target, permanent: true, preserveMethod: true)
                        : Results.NotFound())
                .AllowAnonymous()
                .ExcludeFromDescription()
                .WithMetadata(SkipAccessClaimsMetadata.Instance);
        }
    }
}
