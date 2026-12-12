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
        // Agent onboarding (docs/agent-onboarding-plan.md section 3): the enrollment code and the agent secret are the
        // credentials, checked by the handlers, and both routes are rate limited.
        "POST /api/timing/agents/enroll",
        "POST /api/timing/agents/token",
        // Remote configuration: the agent secret is the credential (docs/agent-remote-configuration-plan.md).
        "PUT /api/timing/agents/configuration/schema",
        "GET /api/timing/agents/configuration",
        "POST /api/timing/agents/configuration/status",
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
