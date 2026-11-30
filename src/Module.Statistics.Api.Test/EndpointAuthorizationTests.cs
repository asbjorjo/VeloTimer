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
        // The build-time OpenAPI document, mapped in Development only.
        "GET /openapi/{documentName}.json",
        // Public statistics: activity, best results, hall of fame and the public results pages.
        "GET /api/statistics/activity",
        "GET /api/statistics/best-results",
        "GET /api/statistics/hall-of-fame",
        "GET /api/statistics/public/discovery",
        "GET /api/statistics/public/facilities/{facilityId}/lap-totals",
        "GET /api/statistics/public/facilities/{facilityId}/latest",
        "GET /api/statistics/public/facilities/{facilityId}/leaderboard",
        "GET /api/statistics/public/results",
        // Pre-existing anonymous read, not decided by the access-control plan: raw samples with transponder ids
        // (reported in phase 4 for an owner decision). Remove from this list when it gets a policy.
        "GET /api/statistics/sample/",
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
