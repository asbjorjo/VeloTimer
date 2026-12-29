using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>
/// Facility-scoped public latest, leaderboard and lap-totals endpoints. Each behavior runs on SQLite and,
/// when configured, on an isolated PostgreSQL database, which is the provider that matters in production.
/// </summary>
public sealed class PublicFacilityStatisticsTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Facility = PublicStatisticsTestHost.Facility;

    // ---- latest ----

    [Fact]
    public async Task Latest_NewestFirstAcrossConfigurationsWithLimits() => await AssertLatest(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_Latest_NewestFirstAcrossConfigurationsWithLimits() => await AssertLatest(true);

    private static async Task AssertLatest(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var first = Config("200m");
        var second = Config(first.StatisticsItem);
        var rider = Profile("Rider");
        var rows = new List<object>();
        // 17 eligible entries alternating between the item's two configurations, newest at minute 17.
        for (var minute = 1; minute <= 17; minute++)
            rows.Add(Entry(minute % 2 == 0 ? first : second, rider, 20, T0.AddMinutes(minute),
                id: Guid.Parse($"{minute:D8}-0000-0000-0000-000000000000"), distance: minute == 17 ? null : 200));
        // A tie on TimeEnd is broken by entry ID descending.
        rows.Add(Entry(first, rider, 21, T0.AddMinutes(17), id: Guid.Parse("ffffffff-0000-0000-0000-000000000000")));
        // Newer but ineligible: invalid, private, unlinked, other facility, other item.
        var invalid = Entry(first, rider, 5, T0.AddHours(1));
        invalid.IsValid = false;
        invalid.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        rows.AddRange([invalid, Entry(first, Profile("Private", false), 5, T0.AddHours(1)),
            Entry(first, null, 5, T0.AddHours(1)),
            Entry(first, rider, 5, T0.AddHours(1), PublicStatisticsTestHost.OtherFacility),
            Entry(Config("Lap"), rider, 5, T0.AddHours(1))]);
        await host.SeedAsync(rows.ToArray());
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        using var response = await client.GetAsync(Latest(first.StatisticsItemId, ""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("userId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("transponder", json, StringComparison.OrdinalIgnoreCase);
        var entries = (await response.Content.ReadFromJsonAsync<PublicLatestEntriesDTO>())!.Entries;
        Assert.Equal(PublicFacilityStatisticsQuery.DefaultLatestLimit, entries.Count);
        Assert.Equal(Guid.Parse("ffffffff-0000-0000-0000-000000000000"), entries[0].Id);
        Assert.Equal(Guid.Parse("00000017-0000-0000-0000-000000000000"), entries[1].Id);
        Assert.Equal(Enumerable.Range(4, 14).Reverse().Select(minute => T0.AddMinutes(minute)),
            entries.Skip(1).Select(entry => entry.TimeEnd.UtcDateTime));
        Assert.All(entries, entry => Assert.Equal(TimeSpan.Zero, entry.TimeEnd.Offset));
        Assert.All(entries, entry => Assert.Equal("Rider", entry.ProfileName));
        Assert.All(entries, entry => Assert.Empty(entry.SplitDurations));
        Assert.Null(entries[1].DistanceMetres);
        Assert.Equal(200, entries[2].DistanceMetres);
        Assert.Equal(TimeSpan.FromSeconds(20), entries[2].Duration);
        Assert.Equal(10, entries[2].SpeedMetresPerSecond, 10);

        var three = await Get<PublicLatestEntriesDTO>(client, Latest(first.StatisticsItemId, "&limit=3"));
        Assert.Equal(entries.Take(3).Select(entry => entry.Id), three.Entries.Select(entry => entry.Id));
        Assert.Equal(18, (await Get<PublicLatestEntriesDTO>(client, Latest(first.StatisticsItemId, "&limit=50"))).Entries.Count);
        Assert.Empty((await Get<PublicLatestEntriesDTO>(client, Latest(Guid.NewGuid(), ""))).Entries);

        // Thresholds are strict and apply before the limit: below 21 s skips the 21 s entry and still fills the page;
        // above 20 s leaves only it; a band that excludes everything is empty.
        var faster = (await Get<PublicLatestEntriesDTO>(client, Latest(first.StatisticsItemId, "&durationBelow=21"))).Entries;
        Assert.Equal(PublicFacilityStatisticsQuery.DefaultLatestLimit, faster.Count);
        Assert.Equal(Guid.Parse("00000017-0000-0000-0000-000000000000"), faster[0].Id);
        Assert.All(faster, entry => Assert.Equal(TimeSpan.FromSeconds(20), entry.Duration));
        var slower = (await Get<PublicLatestEntriesDTO>(client, Latest(first.StatisticsItemId, "&durationAbove=20"))).Entries;
        Assert.Equal([Guid.Parse("ffffffff-0000-0000-0000-000000000000")], slower.Select(entry => entry.Id));
        Assert.Empty((await Get<PublicLatestEntriesDTO>(client, Latest(first.StatisticsItemId, "&durationAbove=20&durationBelow=20.5"))).Entries);

        await host.MutateAsync(async storage =>
            (await storage.Set<StatsProfile>().SingleAsync(profile => profile.UserId == rider.UserId)).IsPublic = false);
        Assert.Empty((await Get<PublicLatestEntriesDTO>(client, Latest(first.StatisticsItemId, ""))).Entries);
        if (postgres)
            Assert.Contains(host.Sql.Commands, command => command.Text.Contains("ORDER BY", StringComparison.Ordinal)
                && command.Text.Contains("LIMIT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Latest_MultiEntriesExposeContributorSplits() => await AssertSplits(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_Latest_MultiEntriesExposeContributorSplits() => await AssertSplits(true);

    private static async Task AssertSplits(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var lap = Config("Lap");
        var twoLaps = new StatisticsItem { Id = Guid.NewGuid(), Name = "500m", Distance = 500 };
        var multi = new MultiStatisticsItemConfig
        {
            Id = Guid.NewGuid(), StatisticsItem = twoLaps, ParentConfig = lap, ParentConfigId = lap.Id, Repetitions = 2
        };
        var rider = Profile("Rider");
        var transponder = Guid.NewGuid();
        // Contributors of the first window: 20 s then 21 s. Another transponder's lap in the window never counts.
        var lap1 = Entry(lap, rider, 20, T0.AddSeconds(20), transponder: transponder);
        var lap2 = Entry(lap, rider, 21, T0.AddSeconds(41), transponder: transponder);
        var foreign = Entry(lap, Profile("Other"), 19, T0.AddSeconds(40));
        var complete = MultiEntry(multi, rider, transponder, T0, T0.AddSeconds(41));
        // A later window whose second contributor is missing (lineage no longer matches): no splits.
        var lap3 = Entry(lap, rider, 22, T0.AddSeconds(100), transponder: transponder);
        var partial = MultiEntry(multi, rider, transponder, T0.AddSeconds(78), T0.AddSeconds(130));
        await host.SeedAsync(multi, lap1, lap2, foreign, complete, lap3, partial);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        var entries = (await Get<PublicLatestEntriesDTO>(client, Latest(twoLaps.Id, ""))).Entries;
        Assert.Equal(new[] { partial.Id, complete.Id }, entries.Select(entry => entry.Id));
        Assert.Empty(entries[0].SplitDurations);
        Assert.Equal(new[] { TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(21) }, entries[1].SplitDurations);
        Assert.Equal(TimeSpan.FromSeconds(41), entries[1].Duration);
        Assert.Equal(500 / 41d, entries[1].SpeedMetresPerSecond, 10);
        // The Simple parent item itself has no splits.
        Assert.All((await Get<PublicLatestEntriesDTO>(client, Latest(lap.StatisticsItemId, ""))).Entries,
            entry => Assert.Empty(entry.SplitDurations));

        // An invalid contributor removes the splits rather than showing a misleading one.
        await host.MutateAsync(async storage =>
        {
            var stored = await storage.Set<StatisticsEntry>().SingleAsync(entry => entry.Id == lap1.Id);
            stored.IsValid = false;
            stored.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        });
        Assert.All((await Get<PublicLatestEntriesDTO>(client, Latest(twoLaps.Id, ""))).Entries,
            entry => Assert.Empty(entry.SplitDurations));
    }

    [Fact]
    public async Task Latest_SimpleEntriesExposeIntermediateTimes() => await AssertIntermediates(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_Latest_SimpleEntriesExposeIntermediateTimes() => await AssertIntermediates(true);

    private static async Task AssertIntermediates(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var mid = Guid.NewGuid();
        var config = Config("200m");
        config.IntermediateCoursePointIds = [mid];
        var rider = Profile("Rider");
        var transponder = Guid.NewGuid();
        var withSplit = Entry(config, rider, 12, T0.AddSeconds(12), transponder: transponder);
        // A later attempt of the same rider whose passing at the 100 m line was missed: no intermediate time.
        var missed = Entry(config, rider, 13, T0.AddSeconds(60), transponder: transponder);
        await host.SeedAsync(config, withSplit, missed);
        await host.MutateAsync(async storage =>
        {
            var facilityKey = await storage.Set<StatisticsEntry>().Where(entry => entry.Id == withSplit.Id)
                .Select(entry => entry.FacilityKey).SingleAsync();
            Sample Sample(Guid from, Guid to, double start, double end, double distance, Guid? other = null) => new()
            {
                Id = Guid.NewGuid(), StartPassingId = Guid.NewGuid(), EndPassingId = Guid.NewGuid(),
                TransponderId = other ?? transponder, FacilityKey = facilityKey, CoursePointStartId = from, CoursePointEndId = to,
                TimeStart = T0.AddSeconds(start), TimeEnd = T0.AddSeconds(end), Duration = TimeSpan.FromSeconds(end - start),
                Distance = distance, Speed = distance / (end - start)
            };
            storage.AddRange(
                // Before the start, and another rider passing the 100 m line inside the attempt: neither counts.
                Sample(PublicStatisticsTestHost.End, mid, -20, 0, 100),
                Sample(PublicStatisticsTestHost.Start, mid, 0, 6.2, 100, Guid.NewGuid()),
                Sample(PublicStatisticsTestHost.Start, mid, 0, 6.2, 100),
                Sample(mid, PublicStatisticsTestHost.End, 6.2, 12, 100),
                Sample(PublicStatisticsTestHost.Start, PublicStatisticsTestHost.End, 47, 60, 200));
            await storage.SaveChangesAsync();
        });
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        var entries = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, ""))).Entries;
        Assert.Equal(new[] { missed.Id, withSplit.Id }, entries.Select(entry => entry.Id));
        Assert.Empty(entries[0].Intermediates);
        var split = Assert.Single(entries[1].Intermediates);
        Assert.Equal(mid, split.CoursePointId);
        Assert.Equal(100, split.DistanceMetres);
        Assert.Equal(TimeSpan.FromSeconds(6.2), split.Elapsed);
        Assert.Empty(entries[1].SplitDurations);
    }

    // ---- leaderboard ----

    [Fact]
    public async Task Leaderboard_BestPerRiderInWindowWithCompetitionRanks() => await AssertLeaderboard(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_Leaderboard_BestPerRiderInWindowWithCompetitionRanks() => await AssertLeaderboard(true);

    private static async Task AssertLeaderboard(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config("200m");
        var other = Config(config.StatisticsItem);
        var from = T0.AddHours(1);
        var to = T0.AddHours(2);
        var a = Profile("A");
        var b = Profile("B");
        var c = Profile("C");
        var d = Profile("D");
        var e = Profile("E");
        var invalid = Entry(config, e, 1, from.AddMinutes(1));
        invalid.IsValid = false;
        invalid.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        await host.SeedAsync(
            // A: best 12 s on the other configuration exactly at the inclusive start; a slower one too.
            Entry(other, a, 12, from, id: Guid.Parse("a0000000-0000-0000-0000-000000000001")),
            Entry(config, a, 15, from.AddMinutes(5)),
            // B ties A at 12 s but completes later; B's 10 s lies before the window.
            Entry(config, b, 12, from.AddMinutes(10), id: Guid.Parse("b0000000-0000-0000-0000-000000000001")),
            Entry(config, b, 10, from.AddTicks(-10)),
            // C: 13 s completed after D's; C's 9 s ends exactly at the exclusive end.
            Entry(config, c, 13, from.AddMinutes(40)),
            Entry(config, c, 9, to),
            // D: 13 s twice; the earlier completion is D's best.
            Entry(config, d, 13, from.AddMinutes(30), id: Guid.Parse("d0000000-0000-0000-0000-000000000002")),
            Entry(config, d, 13, from.AddMinutes(25), id: Guid.Parse("d0000000-0000-0000-0000-000000000001")),
            // E has only an invalid entry; faster private, unlinked and other-facility entries never count.
            invalid,
            Entry(config, Profile("Private", false), 1, from.AddMinutes(1)),
            Entry(config, null, 1, from.AddMinutes(1)),
            Entry(config, Profile("Elsewhere"), 1, from.AddMinutes(1), PublicStatisticsTestHost.OtherFacility),
            Entry(Config("Lap"), Profile("Other item"), 1, from.AddMinutes(1)));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var window = $"&from={Format(from)}&to={Format(to)}";

        var rows = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, window))).Rows;
        Assert.Equal(new[] { "A", "B", "D", "C" }, rows.Select(row => row.ProfileName));
        Assert.Equal(new[] { 1, 1, 3, 3 }, rows.Select(row => row.Rank));
        Assert.Equal(Guid.Parse("a0000000-0000-0000-0000-000000000001"), rows[0].EntryId);
        Assert.Equal(Guid.Parse("d0000000-0000-0000-0000-000000000001"), rows[2].EntryId);
        Assert.Equal(TimeSpan.FromSeconds(12), rows[0].Duration);
        Assert.Equal(200 / 12d, rows[0].SpeedMetresPerSecond, 10);
        Assert.Equal(from, rows[0].TimeEnd.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, rows[0].TimeEnd.Offset);

        // The limit cuts inside a tie and never expands it.
        var cut = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, window + "&limit=3"))).Rows;
        Assert.Equal(new[] { "A", "B", "D" }, cut.Select(row => row.ProfileName));
        Assert.Equal(new[] { 1, 1, 3 }, cut.Select(row => row.Rank));

        // Open bounds: all time includes B's 10 s and C's 9 s.
        var all = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, ""))).Rows;
        Assert.Equal(new[] { "C", "B", "A", "D" }, all.Select(row => row.ProfileName));
        Assert.Equal(new[] { 1, 2, 3, 4 }, all.Select(row => row.Rank));
        var untilTo = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, $"&to={Format(to)}"))).Rows;
        Assert.Equal(new[] { "B", "A", "D", "C" }, untilTo.Select(row => row.ProfileName));
        var sinceFrom = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, $"&from={Format(from)}"))).Rows;
        Assert.Equal(new[] { "C", "A", "B", "D" }, sinceFrom.Select(row => row.ProfileName));
        // A non-UTC offset is the same instant.
        var offset = new DateTimeOffset(from).ToOffset(TimeSpan.FromHours(1)).ToString("O");
        Assert.Equal(sinceFrom.Select(row => row.EntryId),
            (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, "&from=" + Uri.EscapeDataString(offset))))
            .Rows.Select(row => row.EntryId));
        Assert.Empty((await Get<PublicLeaderboardDTO>(client, Leaderboard(Guid.NewGuid(), ""))).Rows);

        // Better than 13 s keeps riders whose best in the window is strictly faster (D's 13 s is out).
        var better = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, window + "&durationBelow=13"))).Rows;
        Assert.Equal(new[] { "A", "B" }, better.Select(row => row.ProfileName));
        Assert.Equal(new[] { 1, 1 }, better.Select(row => row.Rank));
        // Worse than 10 s keeps riders whose best is strictly slower: C (best 9 s) and B (best 10 s) are left out
        // rather than shown with a slower entry; ranks count the riders shown.
        var worse = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, "&durationAbove=10"))).Rows;
        Assert.Equal(new[] { "A", "D" }, worse.Select(row => row.ProfileName));
        Assert.Equal(new[] { 1, 2 }, worse.Select(row => row.Rank));
        var band = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, "&durationAbove=9.5&durationBelow=12.5"))).Rows;
        Assert.Equal(new[] { "B", "A" }, band.Select(row => row.ProfileName));
        // The cached all-time board keys on the threshold.
        Assert.Equal(new[] { "C", "B", "A", "D" },
            (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, ""))).Rows.Select(row => row.ProfileName));
        if (postgres)
        {
            var sql = string.Join("\n", host.Sql.Commands.Select(command => command.Text));
            // Every window, bounded or open, probes each (rider, facility) pair's best with LIMIT 1; nothing ranks the
            // window's entries.
            Assert.DoesNotContain("ROW_NUMBER()", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LIMIT 1", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("statistics_entry_total", sql, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ExcludeDernyPacedLeavesOutPacedEntriesAndRanksBestUnpacedTimes() => await AssertDernyFilter(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_ExcludeDernyPacedLeavesOutPacedEntriesAndRanksBestUnpacedTimes() => await AssertDernyFilter(true);

    private static async Task AssertDernyFilter(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config("200m");
        var (a, b) = (Profile("A"), Profile("B"));
        Guid aPaced = Guid.NewGuid(), aUnpaced = Guid.NewGuid(), bPaced = Guid.NewGuid();
        var entries = new[]
        {
            Entry(config, a, 11, T0.AddMinutes(1), id: aPaced), Entry(config, a, 13, T0.AddMinutes(2), id: aUnpaced),
            Entry(config, b, 12, T0.AddMinutes(3), id: bPaced)
        };
        entries[0].DernyPaced = true;
        entries[2].DernyPaced = true;
        await host.SeedAsync(entries.Cast<object>().ToArray());
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        Assert.Equal([bPaced, aUnpaced, aPaced],
            (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, ""))).Entries.Select(e => e.Id));
        // Shown times say whether they are derny-paced, on the cached all-time board (read twice) and a windowed one too.
        Assert.Equal([(bPaced, true), (aUnpaced, false), (aPaced, true)],
            (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, ""))).Entries.Select(e => (e.Id, e.DernyPaced)));
        foreach (var window in new[] { "", "", $"&from={Format(T0)}" })
            Assert.Equal([(aPaced, true), (bPaced, true)],
                (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, window))).Rows.Select(row => (row.EntryId, row.DernyPaced)));
        Assert.False(Assert.Single((await Get<PublicLeaderboardDTO>(client,
            Leaderboard(config.StatisticsItemId, "&excludeDernyPaced=true"))).Rows).DernyPaced);
        Assert.Equal([aUnpaced],
            (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, "&excludeDernyPaced=true"))).Entries.Select(e => e.Id));
        Assert.Equal([aPaced, bPaced],
            (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, ""))).Rows.Select(row => row.EntryId));
        // A's best unpaced time ranks; B has none. The cached all-time board keys on the filter.
        Assert.Equal([aUnpaced],
            (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, "&excludeDernyPaced=true"))).Rows.Select(row => row.EntryId));
        Assert.Equal([aUnpaced], (await Get<PublicLeaderboardDTO>(client,
            Leaderboard(config.StatisticsItemId, $"&from={Format(T0)}&excludeDernyPaced=true"))).Rows.Select(row => row.EntryId));
        Assert.Equal(2, (await Get<PublicLeaderboardDTO>(client,
            Leaderboard(config.StatisticsItemId, "&excludeDernyPaced=false"))).Rows.Count);
    }

    [Fact]
    public async Task ExcludedPeriodsNeverRankButStayInLatestResults() => await AssertExcludedPeriods(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_ExcludedPeriodsNeverRankButStayInLatestResults() => await AssertExcludedPeriods(true);

    private static async Task AssertExcludedPeriods(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config("200m");
        var (a, b) = (Profile("A"), Profile("B"));
        var now = DateTime.UtcNow;
        Guid aRace = Guid.NewGuid(), aSolo = Guid.NewGuid(), bRace = Guid.NewGuid();
        var entries = new[]
        {
            Entry(config, a, 11, now.AddSeconds(-3), id: aRace), Entry(config, a, 13, now.AddSeconds(-2), id: aSolo),
            Entry(config, b, 12, now.AddSeconds(-1), id: bRace)
        };
        entries[0].LeaderboardExclusion = LeaderboardExclusionKind.Race;
        entries[2].LeaderboardExclusion = LeaderboardExclusionKind.Derny;
        await host.SeedAsync(entries.Cast<object>().ToArray());
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        foreach (var window in new[] { "", $"&from={Format(now.AddHours(-1))}" })
            Assert.Equal([aSolo], (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, window))).Rows.Select(row => row.EntryId));
        // Latest results still show them; the star for the day's best goes to the best time that counts.
        var latest = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, "&timeZone=UTC"))).Entries;
        Assert.Equal([bRace, aSolo, aRace], latest.Select(e => e.Id));
        Assert.DoesNotContain(latest, e => e.IsBestOfDay && e.Id != aSolo);
        // Today's best results, and any other period's.
        foreach (var path in new[] { "", $"?facilityId={PublicStatisticsTestHost.Facility}&from={Format(now.AddHours(-1))}" })
            Assert.Equal([aSolo], (await client.GetFromJsonAsync<List<BestStatisticsResultDTO>>("/api/statistics/best-results" + path))!.Select(r => r.Id));
    }

    [Fact]
    public async Task AllTimeAndRunningListsAreReusedWhileClosedWindowsStayLive()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(hallOfFameCacheSeconds: 300);
        var lap = Config("Lap");
        var rider = Profile("Rider");
        await host.SeedAsync(Entry(lap, rider, 20, T0, distance: 250));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var window = $"from={Format(T0.AddHours(-1))}";
        var closed = window + $"&to={Format(T0.AddHours(1))}";
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single((await Get<PublicLeaderboardDTO>(client, Leaderboard(lap.StatisticsItemId, ""))).Rows).Duration);
        Assert.Equal(1, Assert.Single((await Get<PublicLapTotalsDTO>(client, LapTotals(""))).Rows).LapCount);
        Assert.Equal(1, Assert.Single((await Get<PublicLapTotalsDTO>(client, LapTotals(window))).Rows).LapCount);
        Assert.Equal(1, Assert.Single((await Get<PublicLapTotalsDTO>(client, AllLapTotals(window))).Rows).LapCount);
        Assert.Equal(1, Assert.Single((await Get<PublicLapTotalsDTO>(client, LapTotals(closed))).Rows).LapCount);

        await host.MutateAsync(storage =>
        {
            storage.Attach(lap);
            storage.Attach(rider);
            storage.Add(Entry(lap, rider, 15, T0.AddMinutes(1), distance: 250));
            return Task.CompletedTask;
        });
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single((await Get<PublicLeaderboardDTO>(client, Leaderboard(lap.StatisticsItemId, ""))).Rows).Duration);
        Assert.Equal(1, Assert.Single((await Get<PublicLapTotalsDTO>(client, LapTotals(""))).Rows).LapCount);
        // A window running up to now (Today) is reused for Statistics:PublicLiveTotalsCacheSeconds; a closed one is live.
        Assert.Equal(1, Assert.Single((await Get<PublicLapTotalsDTO>(client, LapTotals(window))).Rows).LapCount);
        Assert.Equal(1, Assert.Single((await Get<PublicLapTotalsDTO>(client, AllLapTotals(window))).Rows).LapCount);
        Assert.Equal(2, Assert.Single((await Get<PublicLapTotalsDTO>(client, LapTotals(closed))).Rows).LapCount);
        Assert.Equal(2, Assert.Single((await Get<PublicLapTotalsDTO>(client, AllLapTotals(closed))).Rows).LapCount);
        Assert.Equal(TimeSpan.FromSeconds(15), Assert.Single((await Get<PublicLeaderboardDTO>(client,
            Leaderboard(lap.StatisticsItemId, "&" + window))).Rows).Duration);
    }

    // ---- lap totals ----

    [Fact]
    public async Task LapTotals_CountAndDistancePerRiderWithMeasures() => await AssertLapTotals(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_LapTotals_CountAndDistancePerRiderWithMeasures() => await AssertLapTotals(true);

    private static async Task AssertLapTotals(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var lap = Config("Lap");
        var other = Config(lap.StatisticsItem);
        var from = T0.AddHours(1);
        var to = T0.AddHours(2);
        var many = Profile("Many short");
        var few = Profile("Few long");
        var tieA = Profile("Tie A");
        var tieB = Profile("Tie B");
        var rows = new List<object>();
        // Many short: 4 laps of 250 m = 1000 m.
        for (var index = 0; index < 4; index++)
            rows.Add(Entry(index % 2 == 0 ? lap : other, many, 20, from.AddMinutes(index), distance: index < 2 ? null : 250));
        // Few long: 2 laps of 600 m = 1200 m.
        rows.Add(Entry(lap, few, 20, from.AddMinutes(1), distance: 600));
        rows.Add(Entry(lap, few, 20, from.AddMinutes(2), distance: 600));
        // Tie A and Tie B: 2 laps and 500 m each; ordered by profile name.
        foreach (var profile in new[] { tieB, tieA })
        {
            rows.Add(Entry(lap, profile, 20, from.AddMinutes(3), distance: 250));
            rows.Add(Entry(lap, profile, 20, from.AddMinutes(4), distance: 250));
        }
        // Outside the window (end is exclusive), invalid, private, unlinked, other facility and other item.
        var invalid = Entry(lap, few, 20, from.AddMinutes(5), distance: 600);
        invalid.IsValid = false;
        invalid.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        rows.AddRange([
            Entry(lap, few, 20, to, distance: 600), Entry(lap, few, 20, from.AddTicks(-10), distance: 600), invalid,
            Entry(lap, Profile("Private", false), 20, from.AddMinutes(1)), Entry(lap, null, 20, from.AddMinutes(1)),
            Entry(lap, Profile("Elsewhere"), 20, from.AddMinutes(1), PublicStatisticsTestHost.OtherFacility),
            Entry(Config("200m"), Profile("Sprinter"), 20, from.AddMinutes(1))]);
        await host.SeedAsync(rows.ToArray());
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var window = $"from={Format(from)}&to={Format(to)}";

        var laps = await Get<PublicLapTotalsDTO>(client, LapTotals(window));
        Assert.True(laps.IsAvailable);
        Assert.Equal(lap.StatisticsItemId, laps.StatisticsItemId);
        Assert.Equal(new[] { "Many short", "Few long", "Tie A", "Tie B" }, laps.Rows.Select(row => row.ProfileName));
        Assert.Equal(new long[] { 4, 2, 2, 2 }, laps.Rows.Select(row => row.LapCount));
        Assert.Equal(new double[] { 1000, 1200, 500, 500 }, laps.Rows.Select(row => row.TotalDistanceMetres));
        Assert.Equal(new[] { 1, 2, 2, 2 }, laps.Rows.Select(row => row.Rank));

        var distance = await Get<PublicLapTotalsDTO>(client, LapTotals(window + "&measure=distance"));
        Assert.Equal(new[] { "Few long", "Many short", "Tie A", "Tie B" }, distance.Rows.Select(row => row.ProfileName));
        Assert.Equal(new[] { 1, 2, 3, 3 }, distance.Rows.Select(row => row.Rank));
        Assert.Equal(laps.Rows.Take(2).Select(row => row.ProfileName),
            (await Get<PublicLapTotalsDTO>(client, LapTotals(window + "&limit=2&measure=laps"))).Rows.Select(row => row.ProfileName));

        // Every facility: the same rules without the facility filter, so Elsewhere's lap counts too.
        var everywhere = await Get<PublicLapTotalsDTO>(client, AllLapTotals(window));
        Assert.Equal(new[] { "Many short", "Few long", "Tie A", "Tie B", "Elsewhere" }, everywhere.Rows.Select(row => row.ProfileName));
        Assert.Equal(new long[] { 4, 2, 2, 2, 1 }, everywhere.Rows.Select(row => row.LapCount));
        Assert.Equal(new[] { 1, 2, 2, 2, 5 }, everywhere.Rows.Select(row => row.Rank));

        // Open window: Few long gains the two outside entries (4 laps, 2400 m) and wins the count tie on distance.
        var all = await Get<PublicLapTotalsDTO>(client, LapTotals(""));
        Assert.Equal(new[] { "Few long", "Many short", "Tie A", "Tie B" }, all.Rows.Select(row => row.ProfileName));
        Assert.Equal(new[] { 1, 1, 3, 3 }, all.Rows.Select(row => row.Rank));
        Assert.Equal(2400, all.Rows[0].TotalDistanceMetres);

        if (postgres)
            Assert.Contains(host.Sql.Commands, command => command.Text.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase)
                && command.Text.Contains("SUM(", StringComparison.OrdinalIgnoreCase)
                && !command.Text.Contains("profile_name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LapTotals_DefinitionStates() => await AssertLapDefinitions(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_LapTotals_DefinitionStates() => await AssertLapDefinitions(true);

    private static async Task AssertLapDefinitions(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var missing = await Get<PublicLapTotalsDTO>(client, LapTotals(""));
        Assert.False(missing.IsAvailable);
        Assert.Null(missing.StatisticsItemId);
        Assert.Empty(missing.Rows);

        // The lap uses snapshots only; a missing snapshot is a conflict, never a zero-distance lap.
        var lap = Config("Lap");
        var rider = Profile("Rider");
        var unsnapshotted = Entry(lap, rider, 20, T0.AddHours(3));
        unsnapshotted.DistanceMetres = null;
        await host.SeedAsync(Entry(lap, rider, 20, T0, distance: 333.33), unsnapshotted);
        var before = await Get<PublicLapTotalsDTO>(client, LapTotals($"to={Format(T0.AddHours(1))}"));
        Assert.Equal(333.33, Assert.Single(before.Rows).TotalDistanceMetres, 8);
        Assert.Equal(HttpStatusCode.Conflict, await Status(client, PublicFacilityStatisticsQuery.LapTotalsPath(Facility)));
    }

    // ---- validation ----

    public static TheoryData<string> InvalidRequests()
    {
        var item = Guid.NewGuid().ToString("D");
        var facility = Facility.ToString("D");
        string LatestUrl(string facilityId, string query) => $"/api/statistics/public/facilities/{facilityId}/latest?{query}";
        string Board(string query) => $"/api/statistics/public/facilities/{facility}/leaderboard?{query}";
        string Totals(string query) => $"/api/statistics/public/facilities/{facility}/lap-totals?{query}";
        return new TheoryData<string>
        {
            LatestUrl("no", "itemId=" + item),
            LatestUrl(Guid.Empty.ToString("D"), "itemId=" + item),
            LatestUrl(Guid.NewGuid().ToString("N"), "itemId=" + item),
            LatestUrl(facility, ""),
            LatestUrl(facility, "itemId="),
            LatestUrl(facility, "itemId=" + Guid.Empty.ToString("D")),
            LatestUrl(facility, $"itemId={item}&itemId={item}"),
            LatestUrl(facility, $"itemId={item}&limit=0"),
            LatestUrl(facility, $"itemId={item}&limit=51"),
            LatestUrl(facility, $"itemId={item}&limit=-1"),
            LatestUrl(facility, $"itemId={item}&limit=1.5"),
            LatestUrl(facility, $"itemId={item}&limit="),
            LatestUrl(facility, $"itemId={item}&limit=10&limit=10"),
            LatestUrl(facility, $"itemId={item}&from=2026-01-01T00:00:00Z"),
            LatestUrl(facility, $"itemId={item}&facilityId={facility}"),
            LatestUrl(facility, $"itemId={item}&durationBelow=0"),
            LatestUrl(facility, $"itemId={item}&excludeDernyPaced=yes"),
            LatestUrl(facility, $"itemId={item}&excludeDernyPaced="),
            LatestUrl(facility, $"itemId={item}&excludeDernyPaced=True"),
            LatestUrl(facility, $"itemId={item}&durationBelow=-1"),
            LatestUrl(facility, $"itemId={item}&durationBelow=12,5"),
            LatestUrl(facility, $"itemId={item}&durationBelow=NaN"),
            LatestUrl(facility, $"itemId={item}&durationAbove=86401"),
            LatestUrl(facility, $"itemId={item}&durationAbove="),
            LatestUrl(facility, $"itemId={item}&durationAbove=12&durationBelow=12"),
            LatestUrl(facility, $"itemId={item}&riderDayBest=true"),
            LatestUrl(facility, $"itemId={item}&riderLapCount=true"),
            LatestUrl(facility, $"itemId={item}&riderLapCount=yes&timeZone=Europe%2FOslo"),
            Board($"itemId={item}&riderDayBest=true&timeZone=Europe%2FOslo"),
            Board(""),
            Board($"itemId={item}&from=2026-01-01"),
            Board($"itemId={item}&from=2026-01-01T00:00:00"),
            Board($"itemId={item}&from=yesterday"),
            Board($"itemId={item}&to="),
            Board($"itemId={item}&from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z"),
            Board($"itemId={item}&from=2026-01-01T00:00:00Z&to=2026-01-01T00:00:00Z"),
            Board($"itemId={item}&from=2026-01-01T00:00:00Z&from=2026-01-01T00:00:00Z"),
            Board($"itemId={item}&limit=100"),
            Board($"itemId={item}&measure=laps"),
            Board($"itemId={item}&durationBelow=1e3"),
            Board($"itemId={item}&durationAbove=13&durationBelow=12"),
            Totals("durationBelow=12"),
            Totals("measure=count"),
            Totals("measure="),
            Totals("measure=Laps"),
            Totals("measure=laps&measure=distance"),
            Totals("limit=0"),
            Totals("limit=51"),
            Totals("from=2026-01-01T01:00:00Z&to=2026-01-01T00:00:00Z"),
            Totals("from=2026-01-01"),
            Totals("itemId=" + item),
            PublicFacilityStatisticsQuery.AllFacilitiesLapTotalsPath + "?facilityId=" + facility,
            PublicFacilityStatisticsQuery.AllFacilitiesLapTotalsPath + "?measure=count",
            PublicFacilityStatisticsQuery.AllFacilitiesLapTotalsPath + "?from=2026-01-01",
        };
    }

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task RejectsInvalidRequests(string url)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public void QueryFormattingRoundTripsThroughValidation()
    {
        var from = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.FromHours(1));
        var leaderboard = PublicFacilityStatisticsQuery.ToQuery(
            new PublicLeaderboardRequest(Facility, Guid.NewGuid(), from, null, 25));
        Assert.Equal("2026-01-01T00:00:00.0000000+00:00", leaderboard["from"]);
        Assert.True(PublicFacilityStatisticsQuery.TryParseLeaderboard(Facility.ToString("D"),
            leaderboard.ToDictionary(pair => pair.Key, pair => (string?)pair.Value), out var parsed, out _));
        Assert.Equal(from, parsed!.From);
        Assert.Equal(TimeSpan.Zero, parsed.From!.Value.Offset);
        Assert.Null(parsed.To);
        Assert.Equal("distance", PublicFacilityStatisticsQuery.ToQuery(
            new PublicLapTotalsRequest(Facility, null, null, 10, PublicLapTotalsMeasure.Distance))["measure"]);
        var everywhere = PublicFacilityStatisticsQuery.ToQuery(new PublicLapTotalsRequest(null, from, null, 10, PublicLapTotalsMeasure.Laps));
        Assert.True(PublicFacilityStatisticsQuery.TryParseAllFacilityLapTotals(
            everywhere.ToDictionary(pair => pair.Key, pair => (string?)pair.Value), out var totals, out _));
        Assert.Null(totals!.FacilityId);
        Assert.Equal(from, totals.From);
        Assert.False(PublicFacilityStatisticsQuery.TryParseLapTotals(null, everywhere.ToDictionary(pair => pair.Key, pair => (string?)pair.Value), out _, out _));
        var threshold = PublicFacilityStatisticsQuery.ToQuery(new PublicLatestRequest(Facility, Guid.NewGuid(), 15,
            new PublicDurationThreshold(Below: 12.345)));
        Assert.Equal("12.345", threshold["durationBelow"]);
        Assert.False(threshold.ContainsKey("durationAbove"));
        Assert.True(PublicFacilityStatisticsQuery.TryParseLatest(Facility.ToString("D"),
            threshold.ToDictionary(pair => pair.Key, pair => (string?)pair.Value), out var latest, out _));
        Assert.Equal(new PublicDurationThreshold(12.345), latest!.Threshold);
        var unpaced = PublicFacilityStatisticsQuery.ToQuery(new PublicLeaderboardRequest(Facility, Guid.NewGuid(), null, null, 10,
            ExcludeDernyPaced: true));
        Assert.Equal("true", unpaced["excludeDernyPaced"]);
        Assert.True(PublicFacilityStatisticsQuery.TryParseLeaderboard(Facility.ToString("D"),
            unpaced.ToDictionary(pair => pair.Key, pair => (string?)pair.Value), out var unpacedBoard, out _));
        Assert.True(unpacedBoard!.ExcludeDernyPaced);
        Assert.False(PublicFacilityStatisticsQuery.ToQuery(new PublicLatestRequest(Facility, Guid.NewGuid(), 15)).ContainsKey("excludeDernyPaced"));
        Assert.Throws<ArgumentException>(() => PublicFacilityStatisticsQuery.ToQuery(
            new PublicLatestRequest(Facility, Guid.NewGuid(), 0)));
        Assert.Throws<ArgumentException>(() => PublicFacilityStatisticsQuery.ToQuery(
            new PublicLeaderboardRequest(Facility, Guid.NewGuid(), null, null, 10, new PublicDurationThreshold(10, 11))));
        Assert.Throws<ArgumentException>(() => PublicFacilityStatisticsQuery.ToQuery(
            new PublicLapTotalsRequest(Facility, from, from, 10, PublicLapTotalsMeasure.Laps)));
    }

    /// <summary>
    /// PostgreSQL windowed leaderboards and lap totals read whole hours from the trigger-kept hourly rollup and only
    /// the partial edge hours from the entries; SQLite (no rollup) scans the window. Both give the same answer for
    /// aligned, unaligned, sub-hour and open-ended windows, ties included.
    /// </summary>
    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_HourlyRollupWindowsMatchTheEntryScan()
    {
        await using var postgres = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        await using var sqlite = await PublicStatisticsTestHost.CreateAsync(postgres: false);
        await postgres.SeedAsync([.. HourlyWindowEntries()]);
        await sqlite.SeedAsync([.. HourlyWindowEntries()]);
        using var pgClient = PublicStatisticsDiscoveryTests.Anonymous(postgres);
        using var sqliteClient = PublicStatisticsDiscoveryTests.Anonymous(sqlite);

        (DateTime From, DateTime? To)[] windows =
        [
            (T0, T0.AddHours(6)),
            (T0.AddMinutes(17), T0.AddHours(4).AddMinutes(43)),
            (T0.AddMinutes(5), T0.AddMinutes(50)),
            (T0.AddMinutes(50), T0.AddHours(1).AddMinutes(10)),
            (T0.AddHours(1).AddMinutes(30), null),
            (T0.AddHours(2), T0.AddHours(3).AddSeconds(1))
        ];
        foreach (var (from, to) in windows)
        {
            var window = $"&from={Format(from)}" + (to is { } end ? $"&to={Format(end)}" : "");
            var expected = await Get<PublicLeaderboardDTO>(sqliteClient, Leaderboard(HourlyItem, window + "&limit=50"));
            var actual = await Get<PublicLeaderboardDTO>(pgClient, Leaderboard(HourlyItem, window + "&limit=50"));
            Assert.NotEmpty(expected.Rows);
            Assert.Equal(expected.Rows.Select(row => (row.Rank, row.EntryId, row.ProfileName)),
                actual.Rows.Select(row => (row.Rank, row.EntryId, row.ProfileName)));
            foreach (var measure in new[] { "laps", "distance" })
            {
                var expectedTotals = await Get<PublicLapTotalsDTO>(sqliteClient, LapTotals($"measure={measure}&limit=50" + window));
                var actualTotals = await Get<PublicLapTotalsDTO>(pgClient, LapTotals($"measure={measure}&limit=50" + window));
                Assert.NotEmpty(expectedTotals.Rows);
                Assert.Equal(expectedTotals.Rows.Select(row => (row.Rank, row.ProfileName, row.LapCount, Math.Round(row.TotalDistanceMetres, 6))),
                    actualTotals.Rows.Select(row => (row.Rank, row.ProfileName, row.LapCount, Math.Round(row.TotalDistanceMetres, 6))));
            }
        }
    }

    private static readonly Guid HourlyItem = Guid.Parse("70000000-0000-0000-0000-000000000001");
    private static readonly Guid HourlyLapItem = Guid.Parse("70000000-0000-0000-0000-000000000002");

    /// <summary>The same pseudo-random entries on every call: six riders (one private) over six hours, with ties.</summary>
    private static IEnumerable<object> HourlyWindowEntries()
    {
        var random = new Random(239);
        Guid Next() { var bytes = new byte[16]; random.NextBytes(bytes); return new Guid(bytes); }
        var item = Config(new StatisticsItem { Id = HourlyItem, Name = "200m", Distance = 200 });
        var lap = Config(new StatisticsItem { Id = HourlyLapItem, Name = "Lap", Distance = 250 });
        var profiles = Enumerable.Range(0, 6).Select(index => new StatsProfile
        {
            UserId = Guid.Parse($"71000000-0000-0000-0000-{index:x12}"), ProfileName = $"Rider {index}", IsPublic = index != 5
        }).ToArray();
        for (var index = 0; index < 400; index++)
        {
            var profile = profiles[random.Next(profiles.Length)];
            var end = T0.AddSeconds(random.Next(6 * 3600));
            var entry = Entry(index % 2 == 0 ? item : lap, profile, 10 + random.Next(6), end, id: Next(),
                distance: random.Next(4) == 0 ? null : 250 + random.Next(3));
            if (random.Next(10) == 0)
            {
                entry.IsValid = false;
                entry.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
            }
            yield return entry;
        }
    }

    // ---- helpers ----

    // ---- birthday and best-of-day flags (issue #406) ----

    [Fact]
    public async Task Highlights_FlagBirthdaysAndTheDaysBestInTheRequestedZone() => await AssertHighlights(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_Highlights_FlagBirthdaysAndTheDaysBestInTheRequestedZone() => await AssertHighlights(true);

    private static async Task AssertHighlights(bool postgres)
    {
        // 22:30 UTC on 15 June is 00:30 on 16 June in Oslo (CEST): "today" there is [15 June 22:00Z, 16 June 22:00Z).
        var now = new DateTime(2026, 6, 15, 22, 30, 0, DateTimeKind.Utc);
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres, services =>
        {
            foreach (var clock in services.Where(service => service.ServiceType == typeof(TimeProvider)).ToArray())
                services.Remove(clock);
            services.AddSingleton<TimeProvider>(new FixedClock(now));
        });
        var config = Config("200m");
        var lap = Config("Lap");
        var birthday = Profile("Birthday");
        birthday.BirthDate = new DateOnly(1990, 6, 16);
        var optedOut = Profile("Opted out");
        optedOut.BirthDate = new DateOnly(1985, 6, 16);
        optedOut.ShowBirthday = false;
        var utcBirthday = Profile("UTC birthday");
        utcBirthday.BirthDate = new DateOnly(1992, 6, 15);
        var leapling = Profile("Leapling");
        leapling.BirthDate = new DateOnly(2000, 2, 29);
        Guid yesterdayFast = Guid.NewGuid(), todayBest = Guid.NewGuid(), todaySlow = Guid.NewGuid(), pacedFaster = Guid.NewGuid(),
            todayTie = Guid.NewGuid();
        var entries = new[]
        {
            // Faster, but ridden at 23:50 on 15 June in Oslo: yesterday there.
            Entry(config, utcBirthday, 10, now.AddMinutes(-40), id: yesterdayFast),
            Entry(config, birthday, 12, now.AddMinutes(-25), id: todayBest),
            Entry(config, optedOut, 14, now.AddMinutes(-20), id: todaySlow),
            Entry(config, leapling, 11, now.AddMinutes(-15), id: pacedFaster),
            Entry(config, optedOut, 12, now.AddMinutes(-10), id: todayTie),
            Entry(lap, birthday, 20, now.AddMinutes(-5), distance: 250),
            Entry(lap, optedOut, 20, now.AddMinutes(-4), distance: 250),
        };
        entries[3].DernyPaced = true;
        await host.SeedAsync(entries.Cast<object>().ToArray());
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        const string oslo = "&timeZone=Europe%2FOslo";

        // Without a zone nothing is flagged.
        var plain = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, ""))).Entries;
        Assert.All(plain, entry => Assert.False(entry.IsBirthday || entry.IsBestOfDay));

        var latest = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, oslo))).Entries.ToDictionary(e => e.Id);
        // Only the rider whose birthday it is in Oslo and who shows the flag; the UTC-date birthday is yesterday there.
        Assert.True(latest[todayBest].IsBirthday);
        Assert.False(latest[todaySlow].IsBirthday);
        Assert.False(latest[yesterdayFast].IsBirthday);
        Assert.False(latest[pacedFaster].IsBirthday);
        // The paced 11 s is today's best; yesterday's 10 s does not count.
        Assert.Equal([pacedFaster], latest.Values.Where(e => e.IsBestOfDay).Select(e => e.Id));
        // Without derny-paced times the 12 s pair ties for the day's best.
        var unpaced = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, oslo + "&excludeDernyPaced=true"))).Entries;
        Assert.Equal(new[] { todayBest, todayTie }.Order(), unpaced.Where(e => e.IsBestOfDay).Select(e => e.Id).Order());
        // A threshold hides rows but does not change which time is the day's best.
        var slower = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, oslo + "&durationAbove=11.5"))).Entries;
        Assert.DoesNotContain(slower, e => e.IsBestOfDay);

        var board = (await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, oslo))).Rows;
        Assert.Equal(["Birthday"], board.Where(row => row.IsBirthday).Select(row => row.ProfileName));
        var totals = (await Get<PublicLapTotalsDTO>(client, LapTotals(oslo.TrimStart('&')))).Rows;
        Assert.Equal(["Birthday"], totals.Where(row => row.IsBirthday).Select(row => row.ProfileName));

        // The rider's switch applies to cached boards at once; a private rider is never flagged.
        await host.MutateAsync(async storage =>
            (await storage.Set<StatsProfile>().SingleAsync(profile => profile.UserId == birthday.UserId)).ShowBirthday = false);
        Assert.DoesNotContain((await Get<PublicLeaderboardDTO>(client, Leaderboard(config.StatisticsItemId, oslo))).Rows, row => row.IsBirthday);

        Assert.Equal(HttpStatusCode.BadRequest, await Status(client, Latest(config.StatisticsItemId, "&timeZone=Mars%2FOlympus")));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(client, Leaderboard(config.StatisticsItemId, "&timeZone=")));
    }

    // ---- each rider's best time and laps today ----

    [Fact]
    public async Task Latest_RiderDayBestAndLapCountInTheRequestedZone() => await AssertRiderToday(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_Latest_RiderDayBestAndLapCountInTheRequestedZone() => await AssertRiderToday(true);

    private static async Task AssertRiderToday(bool postgres)
    {
        // 22:30 UTC on 15 June is 00:30 on 16 June in Oslo: "today" there starts at 15 June 22:00Z.
        var now = new DateTime(2026, 6, 15, 22, 30, 0, DateTimeKind.Utc);
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres, services =>
        {
            foreach (var clock in services.Where(service => service.ServiceType == typeof(TimeProvider)).ToArray())
                services.Remove(clock);
            services.AddSingleton<TimeProvider>(new FixedClock(now));
        });
        var config = Config("200m");
        var lap = Config("Lap");
        var fast = Profile("Fast");
        var steady = Profile("Steady");
        var invalid = Entry(lap, steady, 20, now.AddMinutes(-3), distance: 250);
        invalid.IsValid = false;
        invalid.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        Guid yesterday = Guid.NewGuid(), early = Guid.NewGuid(), late = Guid.NewGuid();
        var paced = Entry(config, fast, 10, now.AddMinutes(-12));
        paced.DernyPaced = true;
        await host.SeedAsync(
            // Yesterday in Oslo: faster, but not the best today, and that row gets no day values.
            Entry(lap, fast, 20, now.AddMinutes(-45), distance: 250), Entry(config, fast, 9, now.AddMinutes(-40), id: yesterday),
            paced,
            Entry(config, fast, 12, now.AddMinutes(-20), id: early),
            Entry(config, fast, 13, now.AddMinutes(-10), id: late),
            Entry(config, steady, 14, now.AddMinutes(-8)),
            Entry(lap, fast, 20, now.AddMinutes(-22), distance: 250), Entry(lap, fast, 20, now.AddMinutes(-15), distance: 250),
            Entry(lap, fast, 20, now.AddMinutes(-11), distance: 250, facility: PublicStatisticsTestHost.OtherFacility),
            Entry(lap, fast, 20, now.AddMinutes(-2), distance: 250),
            invalid);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        const string asked = "&timeZone=Europe%2FOslo&riderDayBest=true&riderLapCount=true";

        // Not asked for: neither value is filled in.
        var plain = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, "&timeZone=Europe%2FOslo"))).Entries;
        Assert.All(plain, entry => Assert.True(entry.RiderDayBest is null && entry.RiderLapCount is null));

        var latest = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, asked))).Entries;
        var byRider = latest.GroupBy(entry => entry.ProfileName).ToDictionary(group => group.Key, group => group.ToList());
        // Rows from today carry the rider's whole-day best (the paced 10 s counts); the row from yesterday gets neither value.
        var shown = latest.ToDictionary(entry => entry.Id);
        Assert.All(byRider["Fast"].Where(entry => entry.Id != yesterday), entry => Assert.Equal(TimeSpan.FromSeconds(10), entry.RiderDayBest));
        Assert.All(byRider["Steady"], entry => Assert.Equal(TimeSpan.FromSeconds(14), entry.RiderDayBest));
        Assert.Equal((null, null), (shown[yesterday].RiderDayBest, shown[yesterday].RiderLapCount));
        // Laps run: each row counts the rider's laps here today up to its end (not the lap ridden after, not the other
        // facility's lap, not the invalid one).
        Assert.Equal((1L, 2L, 2L), (shown[early].RiderLapCount, shown[paced.Id].RiderLapCount, shown[late].RiderLapCount));
        Assert.All(byRider["Steady"], entry => Assert.Equal(0L, entry.RiderLapCount));

        // Without derny-paced times the rider's best is the unpaced 12 s; a threshold hides rows but not the best.
        var unpaced = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, asked + "&excludeDernyPaced=true&durationAbove=12.5"))).Entries;
        Assert.All(unpaced.Where(entry => entry.ProfileName == "Fast"), entry => Assert.Equal(TimeSpan.FromSeconds(12), entry.RiderDayBest));
        Assert.DoesNotContain(unpaced, entry => entry.Duration <= TimeSpan.FromSeconds(12.5));

        // Only rows from yesterday: neither day read runs and both values stay null.
        var yesterdayOnly = (await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, asked + "&durationBelow=9.5"))).Entries;
        Assert.Equal(yesterday, Assert.Single(yesterdayOnly).Id);
        Assert.True(yesterdayOnly[0].RiderDayBest is null && yesterdayOnly[0].RiderLapCount is null);
    }

    [Fact]
    public async Task Latest_RiderLapCountIsNullWithoutALapButThePanelStillLoads()
    {
        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        await using var host = await PublicStatisticsTestHost.CreateAsync(false, services =>
        {
            foreach (var clock in services.Where(service => service.ServiceType == typeof(TimeProvider)).ToArray())
                services.Remove(clock);
            services.AddSingleton<TimeProvider>(new FixedClock(now));
        });
        var config = Config("200m");
        await host.SeedAsync(Entry(config, Profile("Rider"), 12, now.AddMinutes(-5)));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        var entry = Assert.Single((await Get<PublicLatestEntriesDTO>(client,
            Latest(config.StatisticsItemId, "&timeZone=Europe%2FOslo&riderDayBest=true&riderLapCount=true"))).Entries);
        Assert.Equal(TimeSpan.FromSeconds(12), entry.RiderDayBest);
        Assert.Null(entry.RiderLapCount);
    }

    [Fact]
    public async Task Highlights_LeaplingsCelebrateOn28FebruaryInOtherYears()
    {
        var now = new DateTime(2027, 2, 28, 12, 0, 0, DateTimeKind.Utc);
        await using var host = await PublicStatisticsTestHost.CreateAsync(false, services =>
        {
            foreach (var clock in services.Where(service => service.ServiceType == typeof(TimeProvider)).ToArray())
                services.Remove(clock);
            services.AddSingleton<TimeProvider>(new FixedClock(now));
        });
        var config = Config("200m");
        var leapling = Profile("Leapling");
        leapling.BirthDate = new DateOnly(2000, 2, 29);
        await host.SeedAsync(Entry(config, leapling, 12, now.AddMinutes(-1)));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.True((await Get<PublicLatestEntriesDTO>(client, Latest(config.StatisticsItemId, "&timeZone=UTC"))).Entries.Single().IsBirthday);
    }

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc);
    }

    private static string Latest(Guid item, string query) =>
        PublicFacilityStatisticsQuery.LatestPath(Facility) + "?itemId=" + item.ToString("D") + query;

    private static string Leaderboard(Guid item, string query) =>
        PublicFacilityStatisticsQuery.LeaderboardPath(Facility) + "?itemId=" + item.ToString("D") + query;

    private static string LapTotals(string query) =>
        PublicFacilityStatisticsQuery.LapTotalsPath(Facility) + "?" + query;

    private static string AllLapTotals(string query) =>
        PublicFacilityStatisticsQuery.AllFacilitiesLapTotalsPath + "?" + query;

    private static string Format(DateTime utc) => Uri.EscapeDataString(new DateTimeOffset(utc).ToString("O"));

    private static async Task<T> Get<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<HttpStatusCode> Status(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        return response.StatusCode;
    }

    private static StatsProfile Profile(string name, bool isPublic = true) =>
        new() { UserId = Guid.NewGuid(), ProfileName = name, IsPublic = isPublic };

    private static SimpleStatisticsItemConfig Config(string name) =>
        Config(new StatisticsItem { Id = Guid.NewGuid(), Name = name, Distance = name == "200m" ? 200 : 250 });

    private static SimpleStatisticsItemConfig Config(StatisticsItem item)
    {
        // The item named Lap is the lap: it takes its distance from the layout and runs from the lap line to itself.
        var lap = item.Name == "Lap";
        if (lap)
        {
            item.DistanceMode = StatisticsDistanceMode.CourseLayout;
            item.Distance = 0;
        }
        return new()
        {
            Id = Guid.NewGuid(), StatisticsItem = item, StatisticsItemId = item.Id,
            CoursePointStart = lap ? PublicStatisticsTestHost.LapLine : PublicStatisticsTestHost.Start,
            CoursePointEnd = lap ? PublicStatisticsTestHost.LapLine : PublicStatisticsTestHost.End
        };
    }

    /// <summary>A lap's recorded snapshot: the given distance, else 250 m for the layout-distance lap.</summary>
    private static double? Snapshot(SimpleStatisticsItemConfig config, double? distance) =>
        distance ?? (config.StatisticsItem.DistanceMode == StatisticsDistanceMode.CourseLayout ? 250 : null);

    private static StatisticsEntry Entry(SimpleStatisticsItemConfig config, StatsProfile? profile, int seconds, DateTime timeEnd,
        Guid? facility = null, Guid? id = null, double? distance = null, Guid? transponder = null) => new()
    {
        Id = id ?? Guid.NewGuid(), StatisticsItem = config.StatisticsItem,
        StatisticsItemConfig = config, StatsProfile = profile, TransponderId = transponder ?? Guid.NewGuid(),
        Duration = TimeSpan.FromSeconds(seconds), Speed = (Snapshot(config, distance) ?? config.StatisticsItem.Distance) / seconds,
        DistanceMetres = Snapshot(config, distance), Facility = new() { Id = facility ?? Facility },
        TimeStart = timeEnd.AddSeconds(-seconds), TimeEnd = timeEnd
    };

    private static StatisticsEntry MultiEntry(MultiStatisticsItemConfig config, StatsProfile profile, Guid transponder,
        DateTime timeStart, DateTime timeEnd) => new()
    {
        Id = Guid.NewGuid(), StatisticsItem = config.StatisticsItem,
        StatisticsItemConfig = config, StatsProfile = profile, TransponderId = transponder,
        Duration = timeEnd - timeStart, Speed = config.StatisticsItem.Distance / (timeEnd - timeStart).TotalSeconds,
        Facility = new() { Id = Facility }, TimeStart = timeStart, TimeEnd = timeEnd
    };
}
