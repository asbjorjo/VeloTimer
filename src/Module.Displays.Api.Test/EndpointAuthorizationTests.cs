using VeloTime.TestSupport;

namespace VeloTime.Module.Displays.Api.Test;

/// <summary>
/// Endpoint inventory (docs/access-control-plan.md phase 4 requirement tests): every Displays API route carries
/// authorization metadata, except the public routes listed here. An admin route can never be public.
/// </summary>
public sealed class EndpointAuthorizationTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly string[] PublicRoutes =
    [
        // Health probes (ServiceDefaults MapDefaultEndpoints), any method.
        "* /alive",
        "* /health",
        // Info screens run unattended without a sign-in: the screen by slug, its composed content and its images.
        "GET /api/displays/assets/{id:guid}",
        "GET /api/displays/slug/{slug}",
        // Who may open the screen, for the WebUI to check viewers against; the key only as a hash.
        "GET /api/displays/slug/{slug}/access",
        "GET /api/displays/slug/{slug}/content",
    ];

    [PostgresFact]
    public void Every_route_requires_authorization_unless_listed_as_public()
    {
        using var factory = new DisplaysApiFactory(database);
        var violations = EndpointAuthorizationInventory.Violations(factory.Services, PublicRoutes);
        Assert.True(violations.Count == 0,
            string.Join(Environment.NewLine, violations) + Environment.NewLine + "Inventory:" + Environment.NewLine +
            EndpointAuthorizationInventory.Describe(factory.Services));
    }
}
