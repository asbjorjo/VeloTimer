using VeloTime.TestSupport;

namespace VeloTime.Module.Notifications.Api.Test;

/// <summary>
/// Endpoint inventory (docs/access-control-plan.md phase 4 requirement tests): every Notifications API route carries
/// authorization metadata, except the public routes listed here. An admin route can never be public.
/// </summary>
public sealed class EndpointAuthorizationTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly string[] PublicRoutes =
    [
        // Health probes (ServiceDefaults MapDefaultEndpoints), any method.
        "* /alive",
        "* /health",
        // The active notices banner is for every reader, signed in or not.
        "GET /api/notifications/active",
    ];

    [PostgresFact]
    public void Every_route_requires_authorization_unless_listed_as_public()
    {
        using var factory = new NotificationsApiFactory(database);
        var violations = EndpointAuthorizationInventory.Violations(factory.Services, PublicRoutes);
        Assert.True(violations.Count == 0,
            string.Join(Environment.NewLine, violations) + Environment.NewLine + "Inventory:" + Environment.NewLine +
            EndpointAuthorizationInventory.Describe(factory.Services));
    }
}
