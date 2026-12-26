using VeloTime.TestSupport;

namespace VeloTime.Module.Facilities.Api.Test;

/// <summary>
/// Endpoint inventory (docs/access-control-plan.md phase 4 requirement tests): every Facilities API route carries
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
        "GET /api/facilities/openapi/v1.json",
        // Public facility, layout, course point and timing point reads (results and hall of fame pages).
        "GET /api/facilities/coursepoint/{id}",
        "GET /api/facilities/coursepoint/{id}/facility",
        "GET /api/facilities/coursepoint/{start}/distance/{end}",
        "GET /api/facilities/facility/",
        "GET /api/facilities/facility/{id:guid}/course-history",
        "GET /api/facilities/facility/{id}",
        "GET /api/facilities/facility/{facilityId}/layouts",
        // Facility visibility snapshot (facility ids and features only), cached by every reader of facility data.
        "GET /api/facilities/subscriptions",
        "GET /api/facilities/layouts/{id}",
        "GET /api/facilities/timingpoint/{id}",
        "GET /api/facilities/timingpoint/{start:guid}/distance/{end:guid}",
    ];

    [Fact]
    public void Every_route_requires_authorization_unless_listed_as_public()
    {
        using var factory = new FacilitiesApiFactory();
        var violations = EndpointAuthorizationInventory.Violations(factory.Services, PublicRoutes);
        Assert.True(violations.Count == 0,
            string.Join(Environment.NewLine, violations) + Environment.NewLine + "Inventory:" + Environment.NewLine +
            EndpointAuthorizationInventory.Describe(factory.Services));
    }
}
