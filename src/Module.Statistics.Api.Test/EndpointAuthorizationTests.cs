using VeloTime.TestSupport;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Endpoint inventory (docs/access-control-plan.md phase 4 requirement tests): every Statistics API route carries
/// authorization metadata, except the public routes listed here. An admin route can never be public.
/// </summary>
public sealed class EndpointAuthorizationTests
{
    private static readonly string[] PublicRoutes =
    [
        // Health probes (ServiceDefaults MapDefaultEndpoints), any method.
        "* /alive",
        "* /health",
        // The OpenAPI document: Development, and wherever OpenApi:Enabled is true (the dev cluster).
        "GET /api/statistics/openapi/v1.json",
        // Public statistics: activity, best results, hall of fame and the public results pages.
        "GET /api/statistics/activity",
        "GET /api/statistics/best-results",
        "GET /api/statistics/hall-of-fame",
        "GET /api/statistics/hall-of-fame/categories",
        "GET /api/statistics/public/discovery",
        "GET /api/statistics/public/facilities/{facilityId}/lap-totals",
        "GET /api/statistics/public/lap-totals",
        "GET /api/statistics/public/facilities/{facilityId}/latest",
        "GET /api/statistics/public/facilities/{facilityId}/leaderboard",
        "GET /api/statistics/public/results",
        // Busy hours and air density at published facilities, counts only (api/statistics-public-patterns-contract.md).
        "GET /api/statistics/public/facilities/{facilityId:guid}/busy-hours",
        "GET /api/statistics/public/facilities/{facilityId:guid}/conditions-profile",
        // Public riders on track, live (docs/live-rider-feed-plan.md "Facility stream").
        "GET /api/statistics/public/facilities/{facilityId:guid}/live",
    ];

    [Fact]
    public void Every_route_requires_authorization_unless_listed_as_public()
    {
        using var factory = new StatisticsApiFactory();
        var violations = EndpointAuthorizationInventory.Violations(factory.Services, PublicRoutes);
        Assert.True(violations.Count == 0,
            string.Join(Environment.NewLine, violations) + Environment.NewLine + "Inventory:" + Environment.NewLine +
            EndpointAuthorizationInventory.Describe(factory.Services));
    }
}
