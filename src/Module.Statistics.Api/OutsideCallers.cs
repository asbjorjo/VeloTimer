using Microsoft.AspNetCore.Authorization;
using VeloTime.Module.Statistics.Interface;

namespace VeloTime.Module.Statistics.Api;

/// <summary>
/// Reads that show riders by name with exact times: services inside the cluster make them without a token (info
/// screens, the WebUI's live relay, the MCP server's track tools), but a caller from outside needs a signed-in user.
/// The API host's gateway route sets <see cref="StatisticsCallers.OutsideHeader"/> on every request it forwards (charts
/// module-statistics-api httpRoute), replacing whatever the caller sent, so a caller from outside always carries it.
/// </summary>
internal static class OutsideCallers
{
    internal const string SignedInPolicy = "Statistics.SignedInFromOutside";

    internal static void AddOutsideCallers(this AuthorizationBuilder authorization) =>
        authorization.AddPolicy(SignedInPolicy, policy => policy.RequireAssertion(context =>
            context.User.Identity?.IsAuthenticated == true ||
            context.Resource is HttpContext http && !IsSignedOutOutside(http)));

    /// <summary>Whether the request is made for a signed-out visitor.</summary>
    internal static bool IsSignedOutOutside(HttpContext http) =>
        http.User.Identity?.IsAuthenticated != true && http.Request.Headers.ContainsKey(StatisticsCallers.OutsideHeader);
}
