using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.TestSupport;

namespace VeloTime.Module.Notifications.Api.Test;

[Trait("Category", "PostgreSQL")]
public sealed class BugReportsApiTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly Claim[] Admin = [new("sub", "admin"),
        .. AccessRoles.Find(AccessRoles.PlatformAdmin)!.Permissions.Select(p => new Claim(AccessClaims.ClaimType, $"{p}|platform|"))];
    private static readonly CreateBugReportRequest Request =
        new("Team pursuit", "https://veloti.me/me/teams", "2.19.0", "nb-NO", " The gap is wrong. ", " ", "Browser, 390 x 844 @3x");

    private static HttpClient Client(NotificationsApiFactory factory, params Claim[] claims)
    {
        var client = factory.CreateContractClient();
        if (claims.Length > 0) factory.Authenticate(client, claims);
        return client;
    }

    private static async Task<IReadOnlyList<BugReportDTO>> List(HttpClient admin, bool handled = false) =>
        (await admin.GetFromJsonAsync<List<BugReportDTO>>($"{BugReportRoutes.Administration}?handled={(handled ? "true" : "false")}"))!;

    private static async Task<IEnumerable<Guid>> Notices(HttpClient client) =>
        (await client.GetFromJsonAsync<ActiveNotificationsDTO>(NotificationRoutes.Active))!.Items.Select(notice => notice.Id);

    [PostgresFact]
    public async Task AReport_ReachesPlatformAdminsWithANotice_UntilItIsHandled()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        using var rider = Client(factory, new("sub", "rider"), new("name", "Kari Rider"));
        using var admin = Client(factory, Admin);

        using var created = await rider.PostAsJsonAsync(BugReportRoutes.Create, Request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var report = Assert.Single(await List(admin));
        Assert.Equal(("Kari Rider", "The gap is wrong.", null, "Team pursuit"), (report.ReporterName, report.WhatHappened, report.Steps, report.Feature));
        Assert.Contains(report.Id, await Notices(admin));
        Assert.DoesNotContain(report.Id, await Notices(rider));

        var handled = BugReportRoutes.Handled.Replace("{id:guid}", report.Id.ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(handled, new SetBugReportHandledRequest(true))).StatusCode);
        Assert.Empty(await List(admin));
        Assert.NotNull(Assert.Single(await List(admin, handled: true)).HandledAtUtc);
        Assert.DoesNotContain(report.Id, await Notices(admin));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(handled, new SetBugReportHandledRequest(false))).StatusCode);
        Assert.Single(await List(admin));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{BugReportRoutes.Administration}/{report.Id}")).StatusCode);
        Assert.Empty(await List(admin));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync(handled, new SetBugReportHandledRequest(true))).StatusCode);
    }

    [PostgresFact]
    public async Task OnlyPlatformAdminsReadReports_AndOnlySignedInUsersSendThem()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        using var anonymous = Client(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(BugReportRoutes.Create, Request)).StatusCode);

        // A facility admin manages notices at the facility, but reports are about every facility.
        using var facilityAdmin = Client(factory, [new("sub", "facility-admin"),
            .. AccessRoles.Find(AccessRoles.FacilityAdmin)!.Permissions.Select(p => new Claim(AccessClaims.ClaimType, $"{p}|facility|{Guid.NewGuid():D}"))]);
        Assert.Equal(HttpStatusCode.Forbidden, (await facilityAdmin.GetAsync(BugReportRoutes.Administration)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await facilityAdmin.DeleteAsync($"{BugReportRoutes.Administration}/{Guid.NewGuid()}")).StatusCode);
    }

    [PostgresFact]
    public async Task InvalidReportsAndTooManyInADay_AreRefused()
    {
        await database.ResetAsync();
        using var factory = new NotificationsApiFactory(database);
        using var rider = Client(factory, new Claim("sub", "rider"));
        Assert.Equal(HttpStatusCode.BadRequest, (await rider.PostAsJsonAsync(BugReportRoutes.Create, Request with { WhatHappened = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rider.PostAsJsonAsync(BugReportRoutes.Create,
            Request with { WhatHappened = new('x', BugReportLimits.MaximumWhatHappenedLength + 1) })).StatusCode);

        for (var sent = 0; sent < BugReportLimits.MaximumPerUser; sent++)
            Assert.Equal(HttpStatusCode.Created, (await rider.PostAsJsonAsync(BugReportRoutes.Create, Request)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await rider.PostAsJsonAsync(BugReportRoutes.Create, Request)).StatusCode);

        using var other = Client(factory, new Claim("sub", "other"));
        Assert.Equal(HttpStatusCode.Created, (await other.PostAsJsonAsync(BugReportRoutes.Create, Request)).StatusCode);
    }
}
