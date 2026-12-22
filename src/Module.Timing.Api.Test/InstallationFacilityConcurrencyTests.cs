using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Service;
using VeloTime.Module.Timing.Storage;
using VeloTime.TestSupport;
using static VeloTime.Module.Timing.Api.Test.FacilityScopeFixtures;

namespace VeloTime.Module.Timing.Api.Test;

/// <summary>Facility edits of one installation run one at a time, so they need the real server's locks (#151).</summary>
public sealed class InstallationFacilityConcurrencyTests(PostgreSqlTimingApiFactory factory) : IClassFixture<PostgreSqlTimingApiFactory>, IAsyncLifetime
{
    private static readonly Guid FacilityC = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly DateTime September = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), October = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    public Task InitializeAsync() =>
        IntegrationEnvironment.IsMissing("VELOTIME_TEST_OUTBOX_POSTGRES") ? Task.CompletedTask : factory.InitializeDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [PostgreSqlOutboxFact]
    public async Task OverlappingDatedSaves_LeaveOneContinuousHistory()
    {
        var (installation, _) = await SeedInstallationAsync(factory, "agent-race", FacilityA);
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
        Task<HttpResponseMessage>[] saves;
        await using (var transaction = await storage.Database.BeginTransactionAsync())
        {
            await InstallationFacilityService.LockAsync(storage, installation, CancellationToken.None);
            saves = [Save(client, installation, "agent-race", FacilityB, September), Save(client, installation, "agent-race", FacilityC, October)];
            await WaitForBlockedAsync(storage, 2);
            await transaction.CommitAsync();
        }

        Assert.All(await Task.WhenAll(saves), response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var history = await storage.Set<InstallationFacilityAssignment>().AsNoTracking().Where(a => a.InstallationId == installation).ToListAsync();
        history = history.OrderBy(a => a.ValidFromUtc ?? DateTime.MinValue).ToList();
        Assert.Null(Assert.Single(history, a => a.ValidToUtc is null).ValidToUtc);
        Assert.All(history.Zip(history.Skip(1)), pair => Assert.Equal(pair.First.ValidToUtc, pair.Second.ValidFromUtc));
        Assert.Equal(history[^1].FacilityId, (await storage.Set<Installation>().AsNoTracking().SingleAsync(i => i.Id == installation)).Facility);
    }

    [PostgreSqlOutboxFact]
    public async Task AccessIsCheckedAgainstTheHistoryTheSaveReplaces()
    {
        var (installation, _) = await SeedInstallationAsync(factory, "agent-scope", FacilityA);
        using var client = Client(factory, (AccessPermissions.TimingManage, FacilityA), (AccessPermissions.TimingManage, FacilityB));
        await using var scope = factory.Services.CreateAsyncScope();
        var storage = scope.ServiceProvider.GetRequiredService<TimingDbContext>();
        Task<HttpResponseMessage> save;
        await using (var transaction = await storage.Database.BeginTransactionAsync())
        {
            await InstallationFacilityService.LockAsync(storage, installation, CancellationToken.None);
            save = Save(client, installation, "agent-scope", FacilityB, September);
            await WaitForBlockedAsync(storage, 1);
            // Meanwhile October turns out to be at C, which the caller does not manage; the installation is back at A now.
            var assignment = await storage.Set<InstallationFacilityAssignment>().SingleAsync(a => a.InstallationId == installation);
            assignment.ValidToUtc = October;
            storage.AddRange(
                new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation, FacilityId = FacilityC, ValidFromUtc = October, ValidToUtc = October.AddMonths(1) },
                new InstallationFacilityAssignment { Id = Guid.NewGuid(), InstallationId = installation, FacilityId = FacilityA, ValidFromUtc = October.AddMonths(1) });
            await storage.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await save).StatusCode);
        Assert.Equal(3, await storage.Set<InstallationFacilityAssignment>().CountAsync(a => a.InstallationId == installation));
    }

    private static Task<HttpResponseMessage> Save(HttpClient client, Guid installation, string agentId, Guid facility, DateTime from) =>
        client.PutAsJsonAsync($"/api/timing/admin/installations/{installation}", new SaveInstallationRequest(facility, agentId, "MyLaps_X2", "", from));

    /// <summary>Waits until the saves reached the installation's lock, so the test does not depend on timing.</summary>
    private static async Task WaitForBlockedAsync(TimingDbContext storage, int count)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var waiting = await storage.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM pg_locks l JOIN pg_database d ON d.oid = l.database WHERE d.datname = current_database() AND l.locktype = 'advisory' AND NOT l.granted").SingleAsync();
            if (waiting >= count) return;
            await Task.Delay(50);
        }
        Assert.Fail("The saves never waited for the installation's facility lock.");
    }
}
