using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Storage;
using Assert = Xunit.Assert;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Replay-safe plan Phase 4 (C3, decision §6.1): definition edits are dated. Each edit applies from its effective
/// instant, keeps earlier versions, and marks results from that instant dirty for the recompute worker.
/// </summary>
public sealed class StatisticsDefinitionVersioningPostgreSqlTests
{
    private static readonly DateTime X = new(2026, 11, 3, 11, 0, 0, DateTimeKind.Utc);

    [PublicStatisticsPostgreSqlFact]
    public async Task BackdatedItemThresholdSplitsEveryConfigurationAtXAndRecomputesFromX()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        var first = await h.CreateConfig(item.Id);
        var second = await h.CreateConfig(item.Id, PublicStatisticsTestHost.End, PublicStatisticsTestHost.End);
        await h.ClearRequests();

        var edit = new SaveStatisticsItemRequest("Lap", "", 250, null, TimeSpan.FromSeconds(17.5)) { EffectiveFromUtc = X };
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id), edit)).StatusCode);

        foreach (var config in new[] { first, second })
        {
            var versions = await h.Versions(config.Id);
            Assert.Equal(2, versions.Count);
            Assert.Equal((null, X), (versions[0].ValidFromUtc, versions[0].ValidToUtc));
            Assert.Null(versions[0].ItemMaxDuration);
            Assert.Equal((X, null), (versions[1].ValidFromUtc, versions[1].ValidToUtc));
            Assert.Equal(TimeSpan.FromSeconds(17.5), versions[1].ItemMaxDuration);
        }
        var requests = await h.Requests();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal((null, X, (DateTime?)null, RecomputeReason.Definition), (r.TransponderId, r.FromUtc!.Value, r.ToUtc, r.Reason)));

        // The same values again change nothing and schedule nothing.
        await h.ClearRequests();
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id), edit)).StatusCode);
        Assert.Equal(2, (await h.Versions(first.Id)).Count);
        Assert.Empty(await h.Requests());
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task LaterEditsKeepValuesTheyDoNotChangeAndEditsWithoutADateApplyFromNow()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        var config = await h.CreateConfig(item.Id);
        var later = X.AddHours(1);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(30), EffectiveFromUtc = later })).StatusCode);
        // A distance change backdated before the threshold change reaches both later versions; the threshold stays dated.
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("Lap", "", 333) { EffectiveFromUtc = X })).StatusCode);
        var versions = await h.Versions(config.Id);
        Assert.Equal([(null, X, 250f, (TimeSpan?)null), (X, later, 333f, null), (later, null, 333f, TimeSpan.FromSeconds(30))],
            versions.Select(v => (v.ValidFromUtc, v.ValidToUtc, v.Distance, v.MaxDuration)).ToList());

        var before = DateTime.UtcNow;
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(40) })).StatusCode);
        var open = (await h.Versions(config.Id))[^1];
        Assert.InRange(open.ValidFromUtc!.Value, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(40), open.MaxDuration);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task UndatedEditAppliesCoursePointsToAllHistoryAndOtherValuesFromNow()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        var config = await h.CreateConfig(item.Id);
        // An earlier dated threshold edit keeps its own value; only the course points are rewritten before it.
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(30), EffectiveFromUtc = X })).StatusCode);
        await h.ClearRequests();

        var before = DateTime.UtcNow;
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { CoursePointEnd = PublicStatisticsTestHost.Start, MaxDuration = TimeSpan.FromSeconds(40) })).StatusCode);

        var versions = await h.Versions(config.Id);
        Assert.Equal(3, versions.Count);
        Assert.All(versions, v => Assert.Equal(PublicStatisticsTestHost.Start, v.CoursePointEnd));
        Assert.Equal([(TimeSpan?)null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(40)], versions.Select(v => v.MaxDuration).ToList());
        Assert.Equal((null, X), (versions[0].ValidFromUtc, versions[0].ValidToUtc));
        Assert.InRange(versions[2].ValidFromUtc!.Value, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
        // The course point change marks all history dirty.
        Assert.Contains(await h.Requests(), r => r.FromUtc is null && r.Reason == RecomputeReason.Definition);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task RecordedResultsNoLongerBlockStructuralEditsButStillGuardMovesAndDeletes()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        var other = await h.CreateItem("Other");
        var simple = await h.CreateConfig(item.Id);
        var multiRequest = new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Multi, null, null, simple.Id, 2);
        var response = await h.Client.PostAsJsonAsync("/api/statistics/admin/configurations", multiRequest);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var multi = (await response.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;
        await h.Host.SeedAsync(await Entry(h.Host, simple), await Entry(h.Host, multi));

        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(simple.Id),
            ConfigRequest(item.Id) with { CoursePointEnd = PublicStatisticsTestHost.Start, EffectiveFromUtc = X })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(multi.Id),
            multiRequest with { Repetitions = 3, EffectiveFromUtc = X })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("Lap", "", 500) { EffectiveFromUtc = X })).StatusCode);
        Assert.Equal([2, 3], (await h.Versions(multi.Id)).Select(v => v.Repetitions!.Value).ToList());
        Assert.Equal(PublicStatisticsTestHost.Start, (await h.Versions(simple.Id))[^1].CoursePointEnd);

        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.PutAsJsonAsync(ConfigUrl(simple.Id),
            ConfigRequest(other.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.DeleteAsync(ConfigUrl(simple.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.DeleteAsync(ItemUrl(item.Id))).StatusCode);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task SessionBestOnlyIsMultiOnlyVersionedAndPreservedWhenOmitted()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        var simple = await h.CreateConfig(item.Id);
        Assert.Null(simple.SessionBestOnly);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.PostAsJsonAsync("/api/statistics/admin/configurations",
            ConfigRequest(item.Id) with { SessionBestOnly = false })).StatusCode);

        var multiRequest = new SaveStatisticsConfigurationRequest(item.Id, StatisticsConfigurationType.Multi, null, null, simple.Id, 12)
            { SessionBestOnly = true };
        var response = await h.Client.PostAsJsonAsync("/api/statistics/admin/configurations", multiRequest);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var multi = (await response.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;
        Assert.True(multi.SessionBestOnly);

        // Omitted on update keeps the value; an explicit change is a dated, recomputed edit.
        var kept = await h.Client.PutAsJsonAsync(ConfigUrl(multi.Id), multiRequest with { SessionBestOnly = null, Repetitions = 16 });
        Assert.True((await kept.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.SessionBestOnly);
        var changed = await h.Client.PutAsJsonAsync(ConfigUrl(multi.Id), multiRequest with { SessionBestOnly = false, Repetitions = 16, EffectiveFromUtc = X });
        Assert.False((await changed.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!.SessionBestOnly);
        var versions = await h.Versions(multi.Id);
        // History before X keeps every session's best only; from X on (including the later repetitions edit) it doesn't.
        Assert.Equal([true, false, false], versions.Select(v => v.SessionBestOnly!.Value).ToList());
        Assert.Equal(X, versions[0].ValidToUtc);
        Assert.Contains(await h.Requests(), r => r.FromUtc == X && r.Reason == RecomputeReason.Definition);
        Assert.All(await h.Versions(simple.Id), v => Assert.Null(v.SessionBestOnly));
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task DatedEditSetsCurrentValuesInEarlierVersionsAndKeepsItemValues()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        var config = await h.CreateConfig(item.Id);
        var later = X.AddHours(1);
        // History: unbounded until X, 30 s until later, 25 s from later; the item distance changes at later.
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(30), EffectiveFromUtc = X })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(25), EffectiveFromUtc = later })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("Lap", "", 333) { EffectiveFromUtc = later })).StatusCode);
        await h.ClearRequests();

        // Submitting the current 25 s from X replaces the 30 s; the item's later distance stays dated.
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(25), EffectiveFromUtc = X })).StatusCode);
        var versions = await h.Versions(config.Id);
        Assert.Equal([(null, X, 250f, (TimeSpan?)null), (X, later, 250f, TimeSpan.FromSeconds(25)), (later, null, 333f, TimeSpan.FromSeconds(25))],
            versions.Select(v => (v.ValidFromUtc, v.ValidToUtc, v.Distance, v.MaxDuration)).ToList());
        Assert.Contains(await h.Requests(), r => r.FromUtc == X && r.Reason == RecomputeReason.Definition);

        // The same dated edit again changes nothing and schedules nothing.
        await h.ClearRequests();
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(25), EffectiveFromUtc = X })).StatusCode);
        Assert.Equal(3, (await h.Versions(config.Id)).Count);
        Assert.Empty(await h.Requests());
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task AllHistoryEditSetsSubmittedValuesInEveryVersion()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        var config = await h.CreateConfig(item.Id);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(30), EffectiveFromUtc = X })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("Lap", "", 250, TimeSpan.FromSeconds(9)) { EffectiveFromUtc = X })).StatusCode);
        await h.ClearRequests();

        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { MaxDuration = TimeSpan.FromSeconds(30), ApplyToAllHistory = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("Lap", "", 250, TimeSpan.FromSeconds(9)) { ApplyToAllHistory = true })).StatusCode);

        var versions = await h.Versions(config.Id);
        Assert.Equal(2, versions.Count);
        Assert.All(versions, v => Assert.Equal((TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(9)), (v.MaxDuration!.Value, v.ItemMinDuration!.Value)));
        Assert.Contains(await h.Requests(), r => r.FromUtc is null && r.Reason == RecomputeReason.Definition);

        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.PutAsJsonAsync(ConfigUrl(config.Id),
            ConfigRequest(item.Id) with { ApplyToAllHistory = true, EffectiveFromUtc = X })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("Lap", "", 250) { ApplyToAllHistory = true, EffectiveFromUtc = X })).StatusCode);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task PositiveWholeMicrosecondValidationAndWriteAuthorization()
    {
        await using var h = await Harness.Create();
        var item = await h.CreateItem();
        foreach (var ticks in new long[] { -10, 0, 1, 9, 11 })
            Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
                new SaveStatisticsItemRequest("Lap", "", 250, TimeSpan.FromTicks(ticks)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("Lap", "", 250, TimeSpan.FromTicks(10), TimeSpan.FromTicks(10)))).StatusCode);
        foreach (var role in new[] { "user", "timing-admin", "facilities-admin" })
        {
            using var client = h.Host.App.CreateClient();
            client.DefaultRequestHeaders.Add("X-Test-Role", role);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(ItemUrl(item.Id),
                new SaveStatisticsItemRequest("No", "", 250))).StatusCode);
        }
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(h.Host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(ItemUrl(item.Id),
            new SaveStatisticsItemRequest("No", "", 250))).StatusCode);
    }

    private static string ItemUrl(Guid id) => $"/api/statistics/admin/items/{id}";
    private static string ConfigUrl(Guid id) => $"/api/statistics/admin/configurations/{id}";
    private static SaveStatisticsConfigurationRequest ConfigRequest(Guid item) => new(item,
        StatisticsConfigurationType.Simple, PublicStatisticsTestHost.Start, PublicStatisticsTestHost.End, null, null);
    private static async Task<StatisticsEntry> Entry(PublicStatisticsTestHost host, StatisticsConfigurationDTO config)
    {
        var (itemKey, configKey) = (0, 0);
        await host.MutateAsync(async storage =>
        {
            itemKey = await storage.Set<StatisticsItem>().Where(i => i.Id == config.StatisticsItemId).Select(i => i.Key).SingleAsync();
            configKey = await storage.Set<StatisticsItemConfig>().Where(c => c.Id == config.Id).Select(c => c.Key).SingleAsync();
        });
        return Entry(config, itemKey, configKey);
    }

    private static StatisticsEntry Entry(StatisticsConfigurationDTO config, int itemKey, int configKey) => new()
    {
        Id = Guid.NewGuid(), StatisticsItemKey = itemKey, StatisticsItemConfigKey = configKey,
        TransponderId = Guid.NewGuid(), Facility = new() { Id = PublicStatisticsTestHost.Facility },
        TimeStart = X.AddMinutes(-10), TimeEnd = X.AddMinutes(-10).AddSeconds(18),
        Duration = TimeSpan.FromSeconds(18), Speed = 250d / 18
    };

    private sealed class Harness : IAsyncDisposable
    {
        public PublicStatisticsTestHost Host = null!;
        public HttpClient Client = null!;

        public static async Task<Harness> Create()
        {
            var h = new Harness { Host = await PublicStatisticsTestHost.CreateAsync(true) };
            h.Client = h.Host.App.CreateClient();
            h.Client.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
            return h;
        }

        public async Task<StatisticsItemDTO> CreateItem(string name = "Lap")
        {
            var response = await Client.PostAsJsonAsync("/api/statistics/admin/items", new SaveStatisticsItemRequest(name, "", 250));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<StatisticsItemDTO>())!;
        }

        public async Task<StatisticsConfigurationDTO> CreateConfig(Guid item, Guid? start = null, Guid? end = null)
        {
            var response = await Client.PostAsJsonAsync("/api/statistics/admin/configurations",
                ConfigRequest(item) with { CoursePointStart = start ?? PublicStatisticsTestHost.Start, CoursePointEnd = end ?? PublicStatisticsTestHost.End });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<StatisticsConfigurationDTO>())!;
        }

        public async Task<List<StatisticsConfigurationVersionDTO>> Versions(Guid config) =>
            (await Client.GetFromJsonAsync<List<StatisticsConfigurationVersionDTO>>($"{ConfigUrl(config)}/versions"))!;

        public async Task<List<RecomputeRequest>> Requests()
        {
            await using var scope = Host.App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<StatisticsDbContext>().Set<RecomputeRequest>().AsNoTracking().ToListAsync();
        }

        public Task ClearRequests() => Host.MutateAsync(db => db.Set<RecomputeRequest>().ExecuteDeleteAsync());

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            if (Host is not null) await Host.DisposeAsync();
        }
    }
}
