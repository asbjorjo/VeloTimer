using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VeloTime.TestSupport;
using VeloTime.WebUI.Mud.Services;

namespace VeloTime.Platform.Test;

/// <summary>
/// Endpoint inventory for the WebUI host and its BFF (docs/access-control-plan.md phase 4 requirement tests): every
/// route carries authorization metadata, except the public routes listed here. An admin route can never be public.
/// </summary>
public sealed class WebUiEndpointAuthorizationTests
{
    private static readonly string[] PublicRoutes =
    [
        // Public pages without [Authorize]; Razor component endpoints take GET and the form POST (antiforgery checked).
        "GET /", "POST /",
        "GET /Error", "POST /Error",
        "GET /about/privacy", "POST /about/privacy",
        "GET /about/terms", "POST /about/terms",
        "GET /about/velotime", "POST /about/velotime",
        "GET /access-denied", "POST /access-denied",
        "GET /hall-of-fame", "POST /hall-of-fame",
        "GET /facilities", "POST /facilities",
        "GET /results", "POST /results",
        "GET /results/{FacilityId}/{ItemId}", "POST /results/{FacilityId}/{ItemId}",
        "GET /results/{FacilityId}/{ItemId}/{ConfigurationId}", "POST /results/{FacilityId}/{ItemId}/{ConfigurationId}",
        // Old rider page paths answer 308 to their place under /me (docs/rider-overview-plan.md "Redirects").
        "GET /sessions", "GET /sessions/{id:guid}", "GET /personal-bests", "GET /live", "GET /live/squad", "GET /transponders",
        "GET /transponders/{id:guid}", "GET /profile",
        // Kubernetes readiness and liveness probes (ServiceDefaults MapDefaultEndpoints), any method.
        "* /alive", "* /health",
        // The Blazor circuit hub, needed by anonymous pages too.
        "* /_blazor", "* /_blazor/disconnect/", "* /_blazor/initializers/", "* /_blazor/negotiate",
        "GET /_framework/opaque-redirect",
        // Static file fallback (files with an extension are public by convention, see staticFilesArePublic).
        "GET /{**path:file}", "HEAD /{**path:file}",
        // Sign-in flow, cookie consent and language choice work before sign-in.
        "GET /authentication/login", "GET /authentication/addprovider/{provider}", "GET /authentication/changepass",
        "POST /authentication/logout",
        "POST /consent",
        "GET /language/state", "POST /language/select",
        // BFF reads for anonymous pages: antiforgery token, facility and layout pickers, public statistics.
        "GET /api/antiforgery",
        "GET /api/maps/basemaps",
        "GET /api/facilities",
        "GET /api/facilities/visible",
        "GET /api/facilities/map",
        "GET /api/facilities/conditions", "GET /api/facilities/{facilityId:guid}/conditions",
        "GET /api/facilities/{facilityId:guid}/conditions/forecast",
        "GET /api/facilities/{facilityId:guid}/layouts",
        "GET /api/layouts/{layoutId:guid}",
        "GET /api/statistics/activity",
        "GET /api/statistics/best-results",
        "GET /api/statistics/hall-of-fame", "GET /api/statistics/hall-of-fame/categories",
        "GET /api/statistics/lap-totals",
        "GET /api/statistics/public/discovery",
        "GET /api/statistics/public/results",
        // Notices: anyone reads the banner and hides a notice (a cookie when signed out, the API when signed in).
        "GET /api/notifications/active",
        "PUT /api/notifications/{id:guid}/hide",
        "DELETE /api/notifications/{id:guid}/hide",
        // Info screens run unattended without a sign-in.
        "GET /d/{slug}", "GET /d/{slug}/b", "GET /d/{slug}/b/{page:int}",
        // Earlier screen addresses: redirects to the short ones.
        "GET /display/{slug}", "GET /display/{slug}/basic", "GET /display/{slug}/basic/{page:int}",
        "GET /bff/displays/assets/{id:guid}", "GET /bff/displays/{slug}/content", "GET /bff/displays/{slug}/frame",
        // The facility live stream behind info screen track maps: what the Statistics API shows anyone.
        "GET /bff/facilities/{facilityId:guid}/live",
        // Strava's push subscription calls the WebUI host unsigned; the Export API behind it can only remove data.
        "GET /webhooks/strava/{key}", "POST /webhooks/strava/{key}",
    ];

    [Fact]
    public void Every_route_requires_authorization_unless_listed_as_public()
    {
        using var factory = new WebApplicationFactory<DisplayPreferenceService>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            // Never connected: the inventory only reads the endpoint data source.
            builder.UseSetting("ConnectionStrings:cache", "127.0.0.1:1,abortConnect=false,connectTimeout=100");
            builder.ConfigureTestServices(services =>
            {
                foreach (var descriptor in services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService)).ToArray())
                    services.Remove(descriptor);
            });
        });

        var violations = EndpointAuthorizationInventory.Violations(factory.Services, PublicRoutes, staticFilesArePublic: true);
        Assert.True(violations.Count == 0,
            string.Join(Environment.NewLine, violations) + Environment.NewLine + "Inventory:" + Environment.NewLine +
            EndpointAuthorizationInventory.Describe(factory.Services, skipStaticFiles: true));
    }
}
