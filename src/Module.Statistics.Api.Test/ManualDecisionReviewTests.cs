using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;
using VeloTime.Module.Statistics.Service.Recompute;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Reviews of manual invalidations a recompute could not keep (docs/replay-safe-statistics-plan.md §5.4).</summary>
public sealed partial class StatisticsManualInvalidationTests
{
    private const string Reviews = Root + "/reviews";
    private static readonly Guid Decider = Guid.Parse("30000000-0000-0000-0000-000000000009");

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task ReviewsRequireEntryModeration(string? role, HttpStatusCode expected)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add(role is null ? "X-Test-Anonymous" : "X-Test-Role", role ?? "true");
        Assert.Equal(expected, (await client.GetAsync(Reviews)).StatusCode);
        Assert.Equal(expected, (await client.PutAsJsonAsync($"{Reviews}/{Guid.NewGuid()}/resolution",
            new ResolveManualDecisionReviewRequest(ManualDecisionReviewResolution.Dismissed))).StatusCode);
    }

    [Theory]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("cursor=nonsense")]
    [InlineData("cursor=2026-11-17T08:00:00|80000000-0000-0000-0000-000000000001")]
    [InlineData("from=2026-11-18T00:00:00Z&to=2026-11-18T00:00:00Z")]
    [InlineData("transponderId=nonsense")]
    public async Task ReviewListRejectsInvalidQueries(string query)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = Admin(host);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Reviews}?{query}")).StatusCode);
    }

    [Theory]
    [InlineData(ManualDecisionReviewResolution.Reapplied, false)]
    [InlineData(ManualDecisionReviewResolution.Dismissed, true)]
    [InlineData((ManualDecisionReviewResolution)7, false)]
    public async Task ResolutionRejectsInvalidRequests(ManualDecisionReviewResolution resolution, bool entry)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = Admin(host);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Resolve(client, Guid.NewGuid(), resolution, entry ? Guid.NewGuid() : null)).StatusCode);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task ABodyWithoutAResolutionIsRejectedAndKeepsTheReviewOpen()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var entry = Entry(Config(), 1);
        await host.SeedAsync(entry);
        await host.SeedAsync(Review(entry, 1, Completed));
        using var client = Admin(host);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Reviews}/{ReviewId(1)}/resolution", new { })).StatusCode);
        Assert.Single((await ReviewPage(client)).Items);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task ReviewsPageNewestFirstAndFilterByItemConfigurationTransponderFacilityAndTime()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var (lap, other) = (Config(), Config());
        var first = Entry(lap, 1);
        var second = Entry(other, 2, completed: Completed.AddDays(1));
        second.Facility = new() { Id = PublicStatisticsTestHost.OtherFacility };
        await host.SeedAsync(first, second);
        // Three reviews share a creation time, as reviews of one recompute do: the ID breaks the tie.
        var reviews = new[]
        {
            Review(first, 1, Completed.AddHours(1)), Review(first, 2, Completed.AddHours(2)), Review(first, 3, Completed.AddHours(2)),
            Review(second, 4, Completed.AddHours(2)), Review(second, 5, Completed.AddHours(3)),
        };
        await host.SeedAsync([.. reviews]);
        using var client = Admin(host);

        var ids = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await ReviewPage(client, "pageSize=2" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}"));
            Assert.InRange(page.Items.Count, 1, 2);
            ids.AddRange(page.Items.Select(item => item.Id));
            cursor = page.Next;
        } while (cursor is not null);
        Assert.Equal(new[] { 5, 4, 3, 2, 1 }.Select(ReviewId), ids);

        async Task Filtered(string query, params int[] expected) =>
            Assert.Equal(expected.Select(ReviewId), (await ReviewPage(client, query)).Items.Select(item => item.Id));
        await Filtered($"statisticsItemId={lap.StatisticsItemId}", 3, 2, 1);
        await Filtered($"statisticsItemConfigId={other.Id}", 5, 4);
        await Filtered($"transponderId={first.TransponderId}", 3, 2, 1);
        await Filtered($"facilityId={PublicStatisticsTestHost.OtherFacility}", 5, 4);
        // The completion time: from is inclusive, to is exclusive.
        await Filtered($"from={second.TimeEnd:O}", 5, 4);
        await Filtered($"to={second.TimeEnd:O}", 3, 2, 1);
        await Filtered($"from={Completed:O}&to={Completed.AddTicks(10):O}", 3, 2, 1);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task ReviewShowsTheDecisionAndReappliesItToTheChangedEntry()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        // The entry kept its ID but its values changed, so the recompute lifted the decision.
        var entry = Entry(Config(), 1);
        await host.SeedAsync(entry);
        await host.SeedAsync(Review(entry, 1, Completed.AddHours(1), ManualDecisionReviewOutcome.Changed, duration: TimeSpan.FromSeconds(9)));
        using var client = Admin(host);

        var review = Assert.Single((await ReviewPage(client)).Items);
        Assert.Equal((ManualDecisionReviewOutcome.Changed, entry.Id, "Lap", entry.StatisticsItemConfig.Id, StatisticsConfigurationType.Simple),
            (review.Outcome, review.EntryId, review.StatisticsItemName, review.StatisticsItemConfigId, review.StatisticsItemConfigType));
        Assert.Equal((TimeSpan.FromSeconds(9), Decider, "Loop fault", PublicStatisticsTestHost.Facility),
            (review.Duration, review.ChangedByUserId, review.Note, review.FacilityId));
        Assert.Equal((entry.Id, entry.Duration, true, null), (review.CurrentEntry!.Id, review.CurrentEntry.Duration,
            review.CurrentEntry.IsValid, review.CurrentEntry.InvalidReason));

        Assert.Equal(HttpStatusCode.NoContent,
            (await Resolve(client, review.Id, ManualDecisionReviewResolution.Reapplied, entry.Id)).StatusCode);

        var marked = Assert.Single((await Page(client)).Items);
        Assert.Equal((true, "Loop fault", (Guid?)Actor), (marked.IsManuallyInvalidated, marked.ManualInvalidationNote, marked.ManualInvalidationChangedByUserId));
        // Multi results built on this one follow, as when an entry is marked by hand.
        Assert.Equal(1, await Requests(host, entry.TransponderId));
        Assert.Empty((await ReviewPage(client)).Items);
        await AssertResolved(host, review.Id, ManualDecisionReviewResolution.Reapplied, entry.Id);
        Assert.Equal(HttpStatusCode.Conflict,
            (await Resolve(client, review.Id, ManualDecisionReviewResolution.Dismissed)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Resolve(client, Guid.NewGuid(), ManualDecisionReviewResolution.Dismissed)).StatusCode);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task RemovedEntryIsComparedWithTheOverlappingEntryOfTheSameConfigurationAndTransponder()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var config = Config();
        // A late passing split one 30 s result into 10 s and 20 s ones.
        var transponder = Guid.NewGuid();
        StatisticsEntry Part(int index, int from, int to, Guid rider) => new()
        {
            Id = Guid.Parse($"80000000-0000-0000-0000-{index:D12}"), StatisticsItem = config.StatisticsItem, StatisticsItemConfig = config,
            Facility = new() { Id = PublicStatisticsTestHost.Facility }, TransponderId = rider,
            TimeStart = Completed.AddSeconds(from), TimeEnd = Completed.AddSeconds(to), Duration = TimeSpan.FromSeconds(to - from), Speed = 12
        };
        var longest = Part(3, 10, 30, transponder);
        var entries = new[] { Part(1, -10, 0, transponder), Part(2, 0, 10, transponder), longest, Part(4, 30, 40, transponder), Part(5, 0, 30, Guid.NewGuid()) };
        await host.SeedAsync([.. entries]);
        var removed = Part(9, 0, 30, transponder);
        ManualDecisionReview Removed(int index, StatisticsEntry entry) => Review(entry, index, Completed.AddHours(index), key: longest);
        await host.SeedAsync(Removed(1, removed), Removed(2, Part(10, 100, 130, transponder)));
        using var client = Admin(host);

        var page = await ReviewPage(client);
        Assert.Null(page.Items[0].CurrentEntry);
        Assert.Equal(longest.Id, page.Items[1].CurrentEntry!.Id);

        // Only an entry that covers the reviewed time can take the decision; a rejected request changes nothing.
        foreach (var entry in new[] { entries[0], entries[4] })
            Assert.Equal(HttpStatusCode.Conflict, (await Resolve(client, ReviewId(1), ManualDecisionReviewResolution.Reapplied, entry.Id)).StatusCode);
        Assert.Equal(2, (await ReviewPage(client)).Items.Count);

        // An entry that was marked by hand since keeps its own decision.
        await Set(client, longest.Id, true, "Marked on the page");
        Assert.Equal(HttpStatusCode.Conflict, (await Resolve(client, ReviewId(1), ManualDecisionReviewResolution.Reapplied, longest.Id)).StatusCode);
        Assert.Equal(StatisticsEntryInvalidReason.ManuallyInvalidated, (await ReviewPage(client)).Items[1].CurrentEntry!.InvalidReason);

        Assert.Equal(HttpStatusCode.NoContent, (await Resolve(client, ReviewId(1), ManualDecisionReviewResolution.Dismissed)).StatusCode);
        Assert.Equal([ReviewId(2)], (await ReviewPage(client)).Items.Select(item => item.Id));
        Assert.Equal("Marked on the page", (await Page(client)).Items.Single(row => row.Id == longest.Id).ManualInvalidationNote);
        await AssertResolved(host, ReviewId(1), ManualDecisionReviewResolution.Dismissed, null);
        // The backlog on the recompute page and its metrics count open reviews only.
        await host.MutateAsync(async storage =>
            Assert.Equal(1, (await StatisticsOperations.ReadBacklogAsync(storage, CancellationToken.None)).ManualDecisionReviews));
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task ReviewOfADeletedConfigurationCanStillBeDismissed()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var entry = Entry(Config(), 1);
        await host.SeedAsync(entry);
        await host.SeedAsync(Review(entry, 1, Completed));
        await host.MutateAsync(async storage =>
        {
            await storage.Set<StatisticsEntry>().ExecuteDeleteAsync();
            await storage.Set<StatisticsItemConfig>().ExecuteDeleteAsync();
            await storage.Set<StatisticsItem>().ExecuteDeleteAsync();
        });
        using var client = Admin(host);
        var review = Assert.Single((await ReviewPage(client)).Items);
        Assert.Null(review.StatisticsItemId);
        Assert.Null(review.StatisticsItemName);
        Assert.Null(review.StatisticsItemConfigId);
        Assert.Null(review.StatisticsItemConfigType);
        Assert.Null(review.CurrentEntry);
        Assert.Equal(HttpStatusCode.NoContent, (await Resolve(client, review.Id, ManualDecisionReviewResolution.Dismissed)).StatusCode);
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task FacilityModerator_SeesAndResolvesOnlyItsFacilitysReviews()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var here = Entry(Config(), 1);
        var elsewhere = Entry(Config(), 2);
        elsewhere.Facility = new() { Id = PublicStatisticsTestHost.OtherFacility };
        // This entry's installation was moved to the other facility after the decision.
        var moved = Entry(Config(), 3);
        moved.Facility = new() { Id = PublicStatisticsTestHost.OtherFacility };
        await host.SeedAsync(here, elsewhere, moved);
        await host.SeedAsync(Review(here, 1, Completed), Review(elsewhere, 2, Completed), Review(moved, 3, Completed, facility: here.FacilityKey));
        using var moderator = Moderator(host, PublicStatisticsTestHost.Facility);

        var page = await ReviewPage(moderator);
        Assert.Equal([ReviewId(3), ReviewId(1)], page.Items.Select(item => item.Id));
        Assert.Null(page.Items[0].CurrentEntry);
        Assert.Equal(here.Id, page.Items[1].CurrentEntry!.Id);
        Assert.Empty((await ReviewPage(moderator, $"facilityId={PublicStatisticsTestHost.OtherFacility}")).Items);

        Assert.Equal(HttpStatusCode.Forbidden, (await Resolve(moderator, ReviewId(2), ManualDecisionReviewResolution.Dismissed)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Resolve(moderator, ReviewId(3), ManualDecisionReviewResolution.Reapplied, moved.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Resolve(moderator, ReviewId(1), ManualDecisionReviewResolution.Reapplied, here.Id)).StatusCode);
        using var admin = Admin(host);
        Assert.Equal([ReviewId(3), ReviewId(2)], (await ReviewPage(admin)).Items.Select(item => item.Id));
        Assert.Equal([here.Id], (await Page(admin)).Items.Where(row => row.IsManuallyInvalidated).Select(row => row.Id));
    }

    private static Guid ReviewId(int index) => Guid.Parse($"90000000-0000-0000-0000-{index:D12}");

    /// <summary>A review of <paramref name="entry"/>; <paramref name="key"/> is a saved entry to take the integer keys from.</summary>
    private static ManualDecisionReview Review(StatisticsEntry entry, int index, DateTime created,
        ManualDecisionReviewOutcome outcome = ManualDecisionReviewOutcome.Removed, TimeSpan? duration = null, StatisticsEntry? key = null,
        short? facility = null) => new()
    {
        Id = ReviewId(index), EntryId = entry.Id, Outcome = outcome, TransponderId = entry.TransponderId,
        StatisticsItemKey = (key ?? entry).StatisticsItemKey, StatisticsItemConfigKey = (key ?? entry).StatisticsItemConfigKey,
        FacilityKey = facility ?? (key ?? entry).FacilityKey, TimeStart = entry.TimeStart, TimeEnd = entry.TimeEnd,
        Duration = duration ?? entry.Duration, DistanceMetres = 250, ChangedByUserId = Decider,
        ChangedAtUtc = new DateTimeOffset(Completed.AddMinutes(5)), Note = "Loop fault", CreatedAtUtc = created
    };

    private static async Task<ManualDecisionReviewsPageDTO> ReviewPage(HttpClient client, string query = "")
    {
        var response = await client.GetAsync($"{Reviews}?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<ManualDecisionReviewsPageDTO>())!;
    }

    private static Task<HttpResponseMessage> Resolve(HttpClient client, Guid id, ManualDecisionReviewResolution resolution, Guid? entryId = null) =>
        client.PutAsJsonAsync($"{Reviews}/{id}/resolution", new ResolveManualDecisionReviewRequest(resolution, entryId));

    private static Task AssertResolved(PublicStatisticsTestHost host, Guid id, ManualDecisionReviewResolution resolution, Guid? entryId) =>
        host.MutateAsync(async storage =>
        {
            var row = await storage.Set<ManualDecisionReview>().AsNoTracking().SingleAsync(review => review.Id == id);
            Assert.Equal((resolution, (Guid?)Actor, entryId), (row.Resolution, row.ResolvedByUserId, row.ResolvedEntryId));
            Assert.NotNull(row.ResolvedAtUtc);
        });
}
