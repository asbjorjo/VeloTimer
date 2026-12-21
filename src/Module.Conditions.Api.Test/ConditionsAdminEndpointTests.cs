using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Conditions.Interface;
using VeloTime.Module.Facilities.Client;
using VeloTime.TestSupport;

namespace VeloTime.Module.Conditions.Api.Test;

/// <summary>The admin routes through the real pipeline: sign-in, the Facilities entry gate and facility.manage on that facility.</summary>
public sealed class ConditionsAdminEndpointTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly Guid Managed = Guid.Parse("ad000000-0000-4000-8000-0000000000a1");
    private static readonly Guid Other = Guid.Parse("ad000000-0000-4000-8000-0000000000a2");

    private static readonly string[] PublicRoutes =
    [
        "* /alive",
        "* /health",
        // Conditions now, shown on Today and the facilities map; the Website rule is checked in the handlers.
        "GET " + ConditionsRoutes.FacilityCurrent,
        "GET " + ConditionsRoutes.FacilitiesCurrent,
        // MET's forecast for the next two days (the MCP server's get_density_forecast); same Website rule.
        "GET " + ConditionsRoutes.FacilityForecast,
        // Internal: Statistics reads it inside the cluster; not routed outside.
        "GET " + ConditionsRoutes.Hours,
    ];

    private ConditionsApiFactory Factory() => new(database,
    [
        // Conditions switched off: admins still read the status and what has been stored.
        new FacilityDTO { Id = Managed, Name = "Managed", Latitude = 59.9, Longitude = 10.7, Elevation = 100, TimeZone = "Europe/Oslo",
            Environment = FacilityEnvironment.Indoor, AtmosphericConditions = false },
        new FacilityDTO { Id = Other, Name = "Other", Latitude = 60, Longitude = 11, Elevation = 100,
            Environment = FacilityEnvironment.Indoor, AtmosphericConditions = true },
    ]);

    private static Claim[] Manager(Guid facility) =>
        [new("sub", "manager"), LegacyTestAccess.FacilityGrant(AccessPermissions.FacilityManage, facility)];

    [PostgresFact]
    public async Task Admins_read_only_facilities_they_manage_even_with_conditions_off()
    {
        await database.ResetAsync();
        await using var factory = Factory();
        using var manager = factory.CreateClient(Manager(Managed));

        var status = await manager.GetFromJsonAsync<FacilityConditionsStatusDTO>($"/api/conditions/admin/facilities/{Managed}");
        Assert.False(status!.Enabled);
        using var history = await manager.GetAsync($"/api/conditions/admin/facilities/{Managed}/history?bucket=day");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        Assert.True(history.Headers.CacheControl!.NoStore);

        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"/api/conditions/admin/facilities/{Other}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync($"/api/conditions/admin/facilities/{Other}/history")).StatusCode);
    }

    [PostgresFact]
    public async Task Admin_routes_need_a_sign_in_and_a_facility_permission()
    {
        await database.ResetAsync();
        await using var factory = Factory();
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/conditions/admin/facilities/{Managed}")).StatusCode);
        using var rider = factory.CreateClient(new Claim("sub", "rider"));
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.GetAsync($"/api/conditions/admin/facilities/{Managed}")).StatusCode);
        // Another facility permission passes the entry gate but not the facility.manage check.
        using var screens = factory.CreateClient(new Claim("sub", "screens"), LegacyTestAccess.FacilityGrant(AccessPermissions.DisplaysManage, Managed));
        Assert.Equal(HttpStatusCode.Forbidden, (await screens.GetAsync($"/api/conditions/admin/facilities/{Managed}/history")).StatusCode);
    }

    [PostgresFact]
    public async Task Observations_start_only_where_they_can_and_only_in_the_past()
    {
        await database.ResetAsync();
        await using var factory = Factory();
        using var manager = factory.CreateClient([.. Manager(Managed), LegacyTestAccess.FacilityGrant(AccessPermissions.FacilityManage, Other)]);
        var path = (Guid facility) => $"/api/conditions/admin/facilities/{facility}/observations";
        var from = DateTimeOffset.UtcNow.AddDays(-10);

        using var started = await manager.PostAsJsonAsync(path(Other), new ObservationBackfillRequest { From = from });
        Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);
        using var future = await manager.PostAsJsonAsync(path(Other), new ObservationBackfillRequest { From = DateTimeOffset.UtcNow.AddDays(1) });
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
        // Conditions are switched off for this facility, so there is nothing to fetch for.
        using var off = await manager.PostAsJsonAsync(path(Managed), new ObservationBackfillRequest { From = from });
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Contains("conditions.observations_unavailable", await off.Content.ReadAsStringAsync());

        using var other = factory.CreateClient(Manager(Managed));
        using var forbidden = await other.PostAsJsonAsync(path(Other), new ObservationBackfillRequest { From = from });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await using var context = database.CreateContext();
        var source = Assert.Single(context.Sources.Where(candidate => candidate.Kind == ConditionsSourceKind.MetObservation));
        Assert.Equal(Other, source.FacilityId);
    }

    [PostgresFact]
    public async Task Forecast_is_refused_for_a_hidden_facility_and_missing_with_conditions_off()
    {
        await database.ResetAsync();
        // Only Managed has Website in effect, and its conditions are switched off.
        await using var factory = new ConditionsApiFactory(database,
        [
            new FacilityDTO { Id = Managed, Name = "Managed", Latitude = 59.9, Longitude = 10.7, Elevation = 100,
                Environment = FacilityEnvironment.Indoor, AtmosphericConditions = false },
            new FacilityDTO { Id = Other, Name = "Other", Latitude = 60, Longitude = 11, Elevation = 100,
                Environment = FacilityEnvironment.Indoor, AtmosphericConditions = true },
        ], websiteFacilities: [Managed]);
        using var anonymous = factory.CreateClient();
        var path = (Guid facility) => ConditionsRoutes.FacilityForecast.Replace("{facilityId:guid}", facility.ToString());

        using var hidden = await anonymous.GetAsync(path(Other));
        Assert.Equal(HttpStatusCode.PaymentRequired, hidden.StatusCode);
        using var off = await anonymous.GetAsync(path(Managed));
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
    }

    [PostgresFact]
    public async Task Every_route_requires_authorization_unless_listed_as_public()
    {
        await using var factory = Factory();
        var violations = EndpointAuthorizationInventory.Violations(factory.Services, PublicRoutes);
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }
}
