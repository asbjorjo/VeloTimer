using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.TestSupport;

namespace VeloTime.Module.Notifications.Api.Test;

[Trait("Category", "PostgreSQL")]
public sealed class NotificationsApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly Claim[] Admin =
        [new("sub", "admin"), new(LegacyTestAccess.PermissionClaimType, LegacyTestAccess.GlobalPermission)];

    private static CreateNotificationRequest Notice(NotificationAudienceKind audience = NotificationAudienceKind.Everyone,
        NotificationSeverity severity = NotificationSeverity.Info) =>
        new(new(new("Title", "Body"), new("Tittel", "Innhold")), severity, new(audience), DateTimeOffset.UtcNow.AddMinutes(-5), null);

    private static async Task<NotificationAdministrationDTO> Create(NotificationsApiFactory factory, CreateNotificationRequest request)
    {
        using var client = factory.CreateContractClient();
        factory.Authenticate(client, Admin);
        using var response = await client.PostAsJsonAsync(NotificationRoutes.Administration, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<NotificationAdministrationDTO>())!;
    }

    [PostgresFact]
    public async Task AnonymousAndInvalidBearerReadThePublicList()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        var everyone = await Create(factory, Notice());
        _ = await Create(factory, Notice(NotificationAudienceKind.Authenticated));

        using var client = factory.CreateContractClient();
        var anonymous = await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active);
        Assert.Equal([everyone.Id], anonymous!.Items.Select(n => n.Id));

        client.DefaultRequestHeaders.Authorization = new("Bearer", "invalid.signed.token");
        using var expired = await client.GetAsync(NotificationRoutes.Active);
        Assert.Equal(HttpStatusCode.OK, expired.StatusCode);
        Assert.Single((await expired.Content.ReadFromJsonAsync<ActiveNotificationsDTO>())!.Items);

        factory.Authenticate(client, new Claim("sub", "rider"));
        Assert.Equal(2, (await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items.Count);
    }

    [PostgresFact]
    public async Task RoleNoticesReachHoldersOfTheAccessRole()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        static CreateNotificationRequest ForRole(string role) =>
            new(new(new("Title", "Body"), new("Tittel", "Innhold")), NotificationSeverity.Info,
                new(NotificationAudienceKind.Role, Role: role), DateTimeOffset.UtcNow.AddMinutes(-5), null);
        var facilityAdmins = await Create(factory, ForRole("facility-admin"));
        var displayAdmins = await Create(factory, ForRole("facility-display-admin"));
        var platformAdmins = await Create(factory, ForRole("platform-admin"));
        var coaches = await Create(factory, ForRole("coach"));

        using var client = factory.CreateContractClient();
        var facility = Guid.NewGuid();
        // A facility-admin grant carries every facility-display-admin permission, so both notices reach it.
        factory.Authenticate(client, [new("sub", "facility-admin"),
            .. AccessRoles.Find("facility-admin")!.Permissions.Select(p => new Claim(AccessClaims.ClaimType, $"{p}|facility|{facility:D}"))]);
        var seen = (await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items.Select(n => n.Id).Order();
        Assert.Equal(new[] { facilityAdmins.Id, displayAdmins.Id }.Order(), seen);

        factory.Authenticate(client, new Claim("sub", "rider"), new Claim(AccessClaims.ClaimType, $"rider.view|rider|{Guid.NewGuid():D}"));
        Assert.Equal([coaches.Id], (await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items.Select(n => n.Id));

        factory.Authenticate(client, Admin);
        Assert.Equal([platformAdmins.Id], (await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items.Select(n => n.Id));

        using var invalid = await client.PostAsJsonAsync(NotificationRoutes.Administration, ForRole("velotime-admin"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [PostgresFact]
    public async Task ServiceClientsSendANoticeToOneUserOnce()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        using var client = factory.CreateContractClient();
        var id = Guid.NewGuid();
        var path = NotificationRoutes.SendToUser.Replace("{id:guid}", id.ToString());
        var request = new SendUserNotificationRequest("rider-1", new(new("Battery", "Low"), new("Batteri", "Lavt")),
            NotificationSeverity.Warning, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(7));

        using var anonymous = await client.PutAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        factory.Authenticate(client, new Claim("sub", "rider-1"));
        using var rider = await client.PutAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.Forbidden, rider.StatusCode);

        Claim[] processor =
        [
            new("sub", Guid.NewGuid().ToString()), new("preferred_username", "service-account-velotime.statistics.processor"),
            new("realm_access", """{"roles":["statistics-processor"]}""", System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.Json)
        ];
        factory.Authenticate(client, processor);
        using var created = await client.PutAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var again = await client.PutAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        using var invalid = await client.PutAsJsonAsync(NotificationRoutes.SendToUser.Replace("{id:guid}", Guid.NewGuid().ToString()),
            request with { RecipientSubject = " " });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        // Only the recipient sees it; the issuer is the caller's realm.
        factory.Authenticate(client, new Claim("sub", "rider-1"));
        var notice = Assert.Single((await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items);
        Assert.Equal((id, NotificationSeverity.Warning, "Battery"), (notice.Id, notice.Severity, notice.Content.English.Title));
        factory.Authenticate(client, new Claim("sub", "rider-2"));
        Assert.Empty((await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items);
        factory.Authenticate(client, Admin);
        var stored = Assert.Single((await client.GetFromJsonAsync<List<NotificationAdministrationDTO>>(NotificationRoutes.Administration))!);
        Assert.Equal(new NotificationAudienceDTO(NotificationAudienceKind.User, null, NotificationsApiFactory.Issuer, "rider-1"), stored.Audience);
    }

    [PostgresFact]
    public async Task AdminRoutesRequireThePermission()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        using var client = factory.CreateContractClient();
        using var anonymous = await client.GetAsync(NotificationRoutes.Administration);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        factory.Authenticate(client, new Claim("sub", "rider"));
        using var denied = await client.GetAsync(NotificationRoutes.Administration);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        factory.Authenticate(client, Admin);
        _ = await Create(factory, Notice());
        var list = await client.GetFromJsonAsync<List<NotificationAdministrationDTO>>(NotificationRoutes.Administration);
        Assert.Single(list!);
    }

    [PostgresFact]
    public async Task FacilityAdminsWriteNoticesForTheirFacilityAndReadersAskForIt()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        using var client = factory.CreateContractClient();
        var facility = Guid.NewGuid();
        factory.Authenticate(client, [new("sub", "facility-admin"),
            .. AccessRoles.Find("facility-admin")!.Permissions.Select(p => new Claim(AccessClaims.ClaimType, $"{p}|facility|{facility:D}"))]);

        using var created = await client.PostAsJsonAsync(NotificationRoutes.Administration, Notice() with { FacilityId = facility });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var notice = (await created.Content.ReadFromJsonAsync<NotificationAdministrationDTO>())!;
        Assert.Equal(facility, notice.FacilityId);
        using var global = await client.PostAsJsonAsync(NotificationRoutes.Administration, Notice());
        Assert.Equal(HttpStatusCode.Forbidden, global.StatusCode);
        using var elsewhere = await client.PostAsJsonAsync(NotificationRoutes.Administration, Notice() with { FacilityId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Forbidden, elsewhere.StatusCode);
        _ = await Create(factory, Notice());
        Assert.Equal([notice.Id], (await client.GetFromJsonAsync<List<NotificationAdministrationDTO>>(NotificationRoutes.Administration))!.Select(n => n.Id));

        factory.Authenticate(client, Admin);
        using var missing = await client.PostAsJsonAsync(NotificationRoutes.Administration, Notice() with { FacilityId = NotificationsApiFactory.MissingFacility });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        Assert.Single((await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items);
        var atFacility = await client.GetFromJsonAsync<ActiveNotificationsDTO>(
            $"{NotificationRoutes.Active}?{NotificationRoutes.FacilityQuery}={facility:D}&{NotificationRoutes.FacilityQuery}={Guid.NewGuid():D}");
        Assert.Equal(2, atFacility!.Items.Count);
        Assert.Equal(facility, Assert.Single(atFacility.Items, n => n.Id == notice.Id).FacilityId);
    }

    [PostgresFact]
    public async Task HideAndShowAgainOverHttp()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        var notice = await Create(factory, Notice(severity: NotificationSeverity.Warning));
        using var client = factory.CreateContractClient();
        var path = $"/api/notifications/{notice.Id}/hide";

        using var anonymous = await client.PutAsJsonAsync(path, new HideNotificationRequest(NotificationHideOption.Day));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        factory.Authenticate(client, new Claim("sub", "rider"));
        using var hidden = await client.PutAsJsonAsync(path, new HideNotificationRequest(NotificationHideOption.Day));
        Assert.Equal(HttpStatusCode.NoContent, hidden.StatusCode);
        var active = await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active);
        Assert.Equal(NotificationHideOption.Day, Assert.Single(active!.Items).Hide!.Option);

        using var session = await client.PutAsJsonAsync(path, new HideNotificationRequest(NotificationHideOption.Session));
        Assert.Equal(HttpStatusCode.BadRequest, session.StatusCode);
        Assert.Equal(NotificationErrorCodes.HideOptionNotAllowed, await Code(session));

        using var shown = await client.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, shown.StatusCode);
        Assert.Null(Assert.Single((await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items).Hide);

        using var unknown = await client.PutAsJsonAsync($"/api/notifications/{Guid.NewGuid()}/hide", new HideNotificationRequest(NotificationHideOption.Good));
        Assert.Equal(HttpStatusCode.NoContent, unknown.StatusCode);
    }

    [PostgresFact]
    public async Task ValidationAndConflictsAreProblems()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        using var client = factory.CreateContractClient();
        factory.Authenticate(client, Admin);

        using var invalid = await client.PostAsJsonAsync(NotificationRoutes.Administration,
            Notice() with { Content = new(new("", "Body"), new("Tittel", "Innhold")) });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(NotificationErrorCodes.Invalid, problem.GetProperty("code").GetString());
        Assert.Equal(NotificationRules.Required, problem.GetProperty("errors").GetProperty("content.english.title")[0].GetString());

        var notice = await Create(factory, Notice());
        using var stale = await client.PostAsJsonAsync($"/api/admin/notifications/{notice.Id}/end", new EndNotificationRequest(notice.Version + 1));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(NotificationErrorCodes.VersionConflict, await Code(stale));

        using var missing = await client.GetAsync($"/api/admin/notifications/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(NotificationErrorCodes.NotFound, await Code(missing));
    }

    [Fact]
    public async Task OpenApiDeclaresBearerSecurity()
    {
        using var factory = new NotificationsApiFactory(database) { EnvironmentName = "Development" };
        using var client = factory.CreateContractClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("Bearer", document.RootElement.GetProperty("components").GetProperty("securitySchemes").EnumerateObject()
            .Select(scheme => scheme.Name));
    }

    private static async Task<string?> Code(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
}
