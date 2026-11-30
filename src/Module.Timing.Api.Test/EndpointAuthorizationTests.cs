using VeloTime.TestSupport;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>
/// Endpoint inventory (docs/access-control-plan.md phase 4 requirement tests): every Timing API route carries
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
        // Pre-existing anonymous reads, not decided by the access-control plan: installation and agent lists and
        // details, facility assignment history and raw samples with transponder ids (reported in phase 4 for an
        // owner decision). Remove from this list when they get a policy.
        "GET /api/timing/agents/",
        "GET /api/timing/agents/{id}",
        "GET /api/timing/installations/",
        "GET /api/timing/installations/{id}",
        "GET /api/timing/installations/{id}/facility-assignments",
        "GET /api/timing/sample/",
    ];

    [Fact]
    public void Every_route_requires_authorization_unless_listed_as_public()
    {
        using var factory = new TimingApiFactory();
        var violations = EndpointAuthorizationInventory.Violations(factory.Services, PublicRoutes);
        Assert.True(violations.Count == 0,
            string.Join(Environment.NewLine, violations) + Environment.NewLine + "Inventory:" + Environment.NewLine +
            EndpointAuthorizationInventory.Describe(factory.Services));
    }
}
