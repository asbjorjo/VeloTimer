using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Notifications.Service;
using VeloTime.Module.Notifications.Storage;

namespace VeloTime.Module.Notifications.Api.Test;

[Trait("Category", "PostgreSQL")]
public sealed class NotificationServiceTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly NotificationReader Rider = new("https://issuer", "rider", ["coach"]);
    private readonly TestClock clock = new(Now);

    private NotificationService Service(NotificationsDbContext? db = null) =>
        new(db ?? database.CreateContext(), clock, NullLogger<NotificationService>.Instance);

    private static readonly Guid FacilityA = Guid.Parse("fa000000-0000-4000-8000-00000000000a");
    private static readonly Guid FacilityB = Guid.Parse("fa000000-0000-4000-8000-00000000000b");

    private async Task<NotificationAdministrationDTO> Create(NotificationSeverity severity = NotificationSeverity.Info,
        NotificationAudienceDTO? audience = null, TimeSpan? startIn = null, TimeSpan? endIn = null, Guid? facilityId = null,
        string title = "T")
    {
        var start = Now + (startIn ?? TimeSpan.FromHours(-1));
        return await Service().CreateAsync(new(new(new(title, "B"), new(title, "B")), severity,
            audience ?? new(NotificationAudienceKind.Everyone), start, endIn is { } e ? Now + e : null, facilityId));
    }

    private static CreateNotificationRequest Request(Guid? facilityId, NotificationAudienceDTO? audience = null) =>
        new(new(new("T", "B"), new("T", "B")), NotificationSeverity.Info, audience ?? new(NotificationAudienceKind.Everyone),
            Now, null, facilityId);

    [PostgresFact]
    public async Task ActiveListAddsTheAskedFacilitiesToTheGlobalNotices()
    {
        await database.ResetAsync();
        var global = await Create();
        var atA = await Create(facilityId: FacilityA);
        var atB = await Create(facilityId: FacilityB);

        Assert.Equal([global.Id], (await Service().ActiveAsync(null)).Items.Select(n => n.Id));
        var forA = await Service().ActiveAsync(null, facilityIds: [FacilityA]);
        Assert.Equal(new[] { global.Id, atA.Id }.Order(), forA.Items.Select(n => n.Id).Order());
        Assert.Equal(FacilityA, Assert.Single(forA.Items, n => n.Id == atA.Id).FacilityId);
        Assert.Null(Assert.Single(forA.Items, n => n.Id == global.Id).FacilityId);
        Assert.Equal(3, (await Service().ActiveAsync(Rider, facilityIds: [FacilityA, FacilityB, Guid.Empty])).Items.Count);
        Assert.Contains(atB.Id, (await Service().ActiveAsync(Rider, facilityIds: [FacilityB])).Items.Select(n => n.Id));
    }

    [PostgresFact]
    public async Task AFacilityRoleNoticeReachesThatRoleAtThatFacilityOnly()
    {
        await database.ResetAsync();
        var notice = await Create(audience: new(NotificationAudienceKind.Role, Role: "facility-admin"), facilityId: FacilityA);
        var adminAtA = new NotificationReader("https://issuer", "a", ["facility-admin"], [("facility-admin", FacilityA)]);
        var adminAtB = new NotificationReader("https://issuer", "b", ["facility-admin"], [("facility-admin", FacilityB)]);

        Assert.Equal([notice.Id], (await Service().ActiveAsync(adminAtA, facilityIds: [FacilityA])).Items.Select(n => n.Id));
        Assert.Empty((await Service().ActiveAsync(adminAtB, facilityIds: [FacilityA])).Items);
        Assert.Empty((await Service().ActiveAsync(Rider, facilityIds: [FacilityA])).Items);
    }

    [PostgresFact]
    public async Task FacilityAdminsManageTheirFacilitiesNoticesOnly()
    {
        await database.ResetAsync();
        var global = await Create();
        var atA = await Create(facilityId: FacilityA);
        var atB = await Create(facilityId: FacilityB);
        var adminOfA = new NotificationAccess([FacilityA]);

        Assert.Equal([atA.Id], (await Service().ListAsync(access: adminOfA)).Select(n => n.Id));
        Assert.Equal(3, (await Service().ListAsync()).Count);

        var created = await Service().CreateAsync(Request(FacilityA), access: adminOfA);
        Assert.Equal(FacilityA, created.FacilityId);
        foreach (var forbidden in new[]
                 {
                     () => Service().CreateAsync(Request(null), access: adminOfA),
                     () => Service().CreateAsync(Request(FacilityB), access: adminOfA),
                     () => Service().CreateAsync(Request(FacilityA, new(NotificationAudienceKind.User, RecipientIssuer: "i", RecipientSubject: "s")), access: adminOfA),
                     () => Service().GetAsync(atB.Id, access: adminOfA),
                     () => Service().EndAsync(global.Id, new(global.Version), access: adminOfA),
                     () => Service().UpdateAsync(atA.Id, new(atA.Version, atA.Content, atA.Severity, atA.Audience, atA.StartsAtUtc, null, FacilityB), access: adminOfA),
                     () => Service().UpdateAsync(atB.Id, new(atB.Version, atB.Content, atB.Severity, atB.Audience, atB.StartsAtUtc, null, FacilityA), access: adminOfA),
                 })
        {
            var error = await Assert.ThrowsAsync<NotificationException>(forbidden);
            Assert.Equal((403, NotificationErrorCodes.Forbidden), (error.StatusCode, error.Code));
        }

        var ended = await Service().EndAsync(atA.Id, new(atA.Version), access: adminOfA);
        Assert.Equal(Now, ended.EndsAtUtc);
        // A platform admin moves a notice between facilities or makes it global.
        var moved = await Service().UpdateAsync(atB.Id, new(atB.Version, atB.Content, atB.Severity, atB.Audience, atB.StartsAtUtc, null, null));
        Assert.Null(moved.FacilityId);
    }

    [PostgresFact]
    public async Task OpenFacilityNoticesBlockFacilityDeletion()
    {
        await database.ResetAsync();
        Assert.Equal(0, (await Service().FacilityDependenciesAsync(FacilityA)).Count);
        _ = await Create(facilityId: FacilityA, startIn: TimeSpan.FromHours(-3), endIn: TimeSpan.FromHours(-1), title: "Old");
        _ = await Create(facilityId: FacilityB, title: "Elsewhere");
        Assert.Equal(0, (await Service().FacilityDependenciesAsync(FacilityA)).Count);

        _ = await Create(facilityId: FacilityA, title: "Track closed");
        _ = await Create(facilityId: FacilityA, startIn: TimeSpan.FromDays(3), title: "Later");
        var dependencies = await Service().FacilityDependenciesAsync(FacilityA);
        Assert.Equal(2, dependencies.Count);
        Assert.Contains("Track closed", dependencies.Description);
    }

    [PostgresFact]
    public async Task ActiveListFiltersAudienceAndTime()
    {
        await database.ResetAsync();
        var everyone = await Create();
        var signedIn = await Create(audience: new(NotificationAudienceKind.Authenticated));
        var role = await Create(audience: new(NotificationAudienceKind.Role, Role: "coach"));
        _ = await Create(audience: new(NotificationAudienceKind.Role, Role: "platform-admin"));
        var user = await Create(audience: new(NotificationAudienceKind.User, RecipientIssuer: "https://issuer", RecipientSubject: "rider"));
        _ = await Create(audience: new(NotificationAudienceKind.User, RecipientIssuer: "https://issuer", RecipientSubject: "other"));
        var soon = await Create(startIn: TimeSpan.FromHours(3));
        _ = await Create(startIn: TimeSpan.FromDays(2));
        _ = await Create(startIn: TimeSpan.FromHours(-3), endIn: TimeSpan.FromHours(-1));

        var anonymous = await Service().ActiveAsync(null);
        Assert.Equal(new[] { soon.Id, everyone.Id }.Order(), anonymous.Items.Select(n => n.Id).Order());
        Assert.Equal(soon.StartsAtUtc, anonymous.NextChangeAtUtc);

        var rider = await Service().ActiveAsync(Rider);
        Assert.Equal(new[] { everyone.Id, signedIn.Id, role.Id, user.Id, soon.Id }.Order(), rider.Items.Select(n => n.Id).Order());
    }

    [PostgresFact]
    public async Task CancelledFutureNoticeIsNotListed()
    {
        await database.ResetAsync();
        var notice = await Create(startIn: TimeSpan.FromHours(2));
        await Service().EndAsync(notice.Id, new(notice.Version));
        Assert.Empty((await Service().ActiveAsync(null)).Items);
    }

    [PostgresFact]
    public async Task MostSevereComesFirst()
    {
        await database.ResetAsync();
        var info = await Create(NotificationSeverity.Info);
        var error = await Create(NotificationSeverity.Error);
        var warning = await Create(NotificationSeverity.Warning);
        Assert.Equal([error.Id, warning.Id, info.Id], (await Service().ActiveAsync(null)).Items.Select(n => n.Id));
    }

    [PostgresFact]
    public async Task HideForGoodAndForADayAndShowAgain()
    {
        await database.ResetAsync();
        var warning = await Create(NotificationSeverity.Warning);
        var info = await Create(NotificationSeverity.Info);

        await Service().HideAsync(warning.Id, Rider, NotificationHideOption.Day);
        await Service().HideAsync(info.Id, Rider, NotificationHideOption.Good);
        await Service().HideAsync(info.Id, Rider, NotificationHideOption.Good); // idempotent

        var active = await Service().ActiveAsync(Rider);
        var day = Assert.Single(active.Items, n => n.Id == warning.Id).Hide!;
        Assert.Equal(NotificationHideOption.Day, day.Option);
        Assert.Equal(Now.AddDays(1), day.HiddenUntilUtc);
        Assert.Null(Assert.Single(active.Items, n => n.Id == info.Id).Hide!.HiddenUntilUtc);
        Assert.Equal(Now.AddDays(1), active.NextChangeAtUtc);
        Assert.All((await Service().ActiveAsync(new("https://issuer", "someone-else", []))).Items, n => Assert.Null(n.Hide));

        clock.Now = Now.AddDays(1).AddSeconds(1);
        Assert.Null(Assert.Single((await Service().ActiveAsync(Rider)).Items, n => n.Id == warning.Id).Hide);

        await Service().UnhideAsync(info.Id, Rider);
        await Service().UnhideAsync(info.Id, Rider);
        Assert.All((await Service().ActiveAsync(Rider)).Items, n => Assert.Null(n.Hide));
    }

    [PostgresFact]
    public async Task HideOptionMustMatchSeverity()
    {
        await database.ResetAsync();
        var info = await Create(NotificationSeverity.Info);
        var error = await Create(NotificationSeverity.Error);

        var day = await Assert.ThrowsAsync<NotificationException>(() => Service().HideAsync(info.Id, Rider, NotificationHideOption.Day));
        Assert.Equal(NotificationErrorCodes.HideOptionNotAllowed, day.Code);
        var good = await Assert.ThrowsAsync<NotificationException>(() => Service().HideAsync(error.Id, Rider, NotificationHideOption.Good));
        Assert.Equal(400, good.StatusCode);
        await Assert.ThrowsAsync<NotificationException>(() => Service().HideAsync(error.Id, Rider, NotificationHideOption.Session));
    }

    [PostgresFact]
    public async Task HidingAnEndedUnknownOrInvisibleNoticeIsANoOp()
    {
        await database.ResetAsync();
        var ended = await Create(startIn: TimeSpan.FromHours(-2), endIn: TimeSpan.FromHours(-1));
        var invisible = await Create(audience: new(NotificationAudienceKind.Role, Role: "platform-admin"));

        await Service().HideAsync(ended.Id, Rider, NotificationHideOption.Good);
        await Service().HideAsync(invisible.Id, Rider, NotificationHideOption.Good);
        await Service().HideAsync(Guid.NewGuid(), Rider, NotificationHideOption.Good);

        await using var db = database.CreateContext();
        Assert.Equal(0, await db.Hides.CountAsync());
    }

    [PostgresFact]
    public async Task UpdateAndEndUseOptimisticVersion()
    {
        await database.ResetAsync();
        var notice = await Create();
        var request = new UpdateNotificationRequest(notice.Version, new(new("New", "B"), new("Ny", "B")), NotificationSeverity.Warning,
            new(NotificationAudienceKind.Everyone), notice.StartsAtUtc, null);

        var updated = await Service().UpdateAsync(notice.Id, request);
        Assert.Equal(2, updated.Version);
        Assert.Equal("New", updated.Content.English.Title);

        var conflict = await Assert.ThrowsAsync<NotificationException>(() => Service().UpdateAsync(notice.Id, request));
        Assert.Equal((409, NotificationErrorCodes.VersionConflict), (conflict.StatusCode, conflict.Code));

        var ended = await Service().EndAsync(notice.Id, new(updated.Version));
        Assert.Equal(Now, ended.EndsAtUtc);
        Assert.Equal(3, ended.Version);
        Assert.Equal(updated.Id, (await Service().GetAsync(notice.Id)).Id);
        var missing = await Assert.ThrowsAsync<NotificationException>(() => Service().GetAsync(Guid.NewGuid()));
        Assert.Equal(404, missing.StatusCode);
    }

    [PostgresFact]
    public async Task InvalidNoticeIsRejectedWithFieldErrors()
    {
        await database.ResetAsync();
        var error = await Assert.ThrowsAsync<NotificationValidationException>(() => Service().CreateAsync(new(
            new(new("", "B"), new("T", "B")), NotificationSeverity.Info, new(NotificationAudienceKind.Role), Now, Now.AddHours(-1))));
        Assert.Equal(["audience.role", "content.english.title", "endsAtUtc"], error.Errors.Keys.Order());
    }

    [PostgresFact]
    public async Task HidesAreDeletedWithTheirNotice()
    {
        await database.ResetAsync();
        var notice = await Create();
        await Service().HideAsync(notice.Id, Rider, NotificationHideOption.Good);
        await using var db = database.CreateContext();
        await db.Notifications.Where(n => n.Id == notice.Id).ExecuteDeleteAsync();
        Assert.Equal(0, await db.Hides.CountAsync());
    }

    [PostgresFact]
    public async Task OldNotificationTablesAreGone()
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(table_name, ',' ORDER BY table_name) FROM information_schema.tables WHERE table_schema = 'notifications'", connection);
        Assert.Equal("bug_report,notice,notice_hide", await command.ExecuteScalarAsync());
    }
}
