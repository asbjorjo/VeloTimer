using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.Module.Statistics.Api.Endpoints;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

public sealed class HallOfFameTests
{
    [Theory]
    [InlineData("lap")]
    [InlineData("200m")]
    [InlineData("1000m")]
    [InlineData("3000m")]
    [InlineData("4000m")]
    public async Task Times_SelectTenPersonalBestsAndFilterBeforeRanking(string category) =>
        await AssertTimes(category, postgres: false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_TimesSelectTenPersonalBests() => await AssertTimes("lap", postgres: true);

    private static async Task AssertTimes(string category, bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config(ItemName(category));
        var profiles = Enumerable.Range(1, 12).Select(index => Profile("Rider " + index)).ToArray();
        var rows = profiles.Select((profile, index) => Entry(config, profile, index + 10)).ToList();
        rows.Add(Entry(config, profiles[0], 50));
        rows.Add(Entry(config, profiles[0], 5, PublicStatisticsTestHost.OtherFacility));
        var invalid = Entry(config, Profile("Invalid"), 1);
        invalid.IsValid = false;
        invalid.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        rows.AddRange([invalid, Entry(config, Profile("Private", false), 1), Entry(config, null, 1)]);
        // Public profiles must only be ranked by entries for the requested item at the requested facility.
        // The other item must not share a hall-of-fame name, since the theory also runs for category "200m".
        rows.Add(Entry(Config("Other item"), Profile("Other item only"), 1));
        rows.Add(Entry(config, Profile("Other facility only"), 7, PublicStatisticsTestHost.OtherFacility));
        await host.SeedAsync(rows.Cast<object>().ToArray());
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var global = await Get(client, $"category={category}");
        Assert.True(global.IsAvailable);
        Assert.Empty(global.Laps);
        Assert.Equal(10, global.Times.Count);
        Assert.Equal("Rider 1", global.Times[0].ProfileName);
        Assert.Equal(TimeSpan.FromSeconds(5), global.Times[0].Duration);
        Assert.Equal(50, global.Times[0].SpeedMetresPerSecond);
        Assert.Equal(PublicStatisticsTestHost.OtherFacility, global.Times[0].FacilityId);
        Assert.Equal(10, global.Times.Select(row => row.ProfileName).Distinct().Count());
        Assert.DoesNotContain(global.Times, row => row.ProfileName == "Other item only");
        Assert.Equal("Other facility only", global.Times[1].ProfileName);
        Assert.Equal(PublicStatisticsTestHost.OtherFacility, global.Times[1].FacilityId);
        var filtered = await Get(client, $"category={category}&facilityId={PublicStatisticsTestHost.Facility}");
        Assert.Equal(TimeSpan.FromSeconds(10), filtered.Times[0].Duration);
        Assert.All(filtered.Times, row => Assert.Equal(PublicStatisticsTestHost.Facility, row.FacilityId));
        Assert.Equal(10, filtered.Times.Count);
        Assert.DoesNotContain(filtered.Times, row => row.ProfileName is "Other item only" or "Other facility only");
        await host.MutateAsync(async storage =>
            (await storage.Set<StatsProfile>().SingleAsync(profile => profile.UserId == profiles[0].UserId)).IsPublic = false);
        Assert.DoesNotContain((await Get(client, $"category={category}")).Times, row => row.ProfileName == "Rider 1");
        if (postgres)
        {
            var sql = string.Join("\n", host.Sql.Commands.Select(command => command.Text));
            // One indexed LIMIT 1 probe per public profile, never a window over the item's history.
            Assert.DoesNotContain("ROW_NUMBER()", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LIMIT 1", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("NOT EXISTS", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
            if (category == "lap")
            {
                // The speed probe compares the speed index's own key columns: a join inside it (item by UUID, profile
                // visibility, facility by UUID) loses the index order, and PostgreSQL reads every rider's whole history.
                var probes = host.Sql.Commands.Select(command => command.Text)
                    .Where(text => text.Contains("ORDER BY s1.speed DESC", StringComparison.Ordinal)).ToList();
                Assert.NotEmpty(probes);
                Assert.All(probes, probe =>
                {
                    var inner = probe[probe.IndexOf("SELECT s1.id", StringComparison.Ordinal)..probe.IndexOf("LIMIT 1", StringComparison.Ordinal)];
                    Assert.DoesNotContain("JOIN", inner, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("s1.statistics_item_key = ", inner, StringComparison.Ordinal);
                });
            }
        }
    }

    [Theory]
    [InlineData("lap", false)]
    [InlineData("200m", false)]
    public async Task Times_LeaveOutDernyPacedEntriesButLapsStillCountThem(string category, bool postgres) =>
        await AssertDernyPaced(category, postgres);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_TimesLeaveOutDernyPacedEntries() => await AssertDernyPaced("lap", postgres: true);

    [Theory]
    [InlineData("lap")]
    [InlineData("200m")]
    public async Task Times_LeaveOutExcludedPeriodsButLapsStillCountThem(string category) => await AssertExcluded(category, postgres: false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_TimesLeaveOutExcludedPeriods() => await AssertExcluded("lap", postgres: true);

    private static async Task AssertExcluded(string category, bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config(ItemName(category));
        var (racer, solo, onlyRaced) = (Profile("Racer"), Profile("Solo"), Profile("Only raced"));
        var raced = Entry(config, racer, 8);
        raced.LeaderboardExclusion = LeaderboardExclusionKind.Race;
        var onlyRace = Entry(config, onlyRaced, 7);
        onlyRace.LeaderboardExclusion = LeaderboardExclusionKind.Other;
        await host.SeedAsync(raced, Entry(config, racer, 12), Entry(config, solo, 10), onlyRace);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        foreach (var query in new[] { $"category={category}", $"category={category}&facilityId={PublicStatisticsTestHost.Facility}" })
        {
            var times = (await Get(client, query)).Times;
            Assert.Equal([("Solo", TimeSpan.FromSeconds(10)), ("Racer", TimeSpan.FromSeconds(12))], times.Select(row => (row.ProfileName, row.Duration)));
        }
        if (category == "lap")
            Assert.Equal([("Only raced", 1L), ("Racer", 2L), ("Solo", 1L)],
                (await Get(client, "category=laps")).Laps.Select(row => (row.ProfileName, row.LapCount)).Order());
    }

    private static async Task AssertDernyPaced(string category, bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config(ItemName(category));
        var (paced, unpaced, onlyPaced) = (Profile("Paced best"), Profile("Unpaced"), Profile("Only paced"));
        var pacedBest = Entry(config, paced, 8);
        pacedBest.DernyPaced = true;
        var onlyPacedEntry = Entry(config, onlyPaced, 7);
        onlyPacedEntry.DernyPaced = true;
        await host.SeedAsync(pacedBest, Entry(config, paced, 12), Entry(config, unpaced, 10), onlyPacedEntry);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        // Each rider's best unpaced time; a rider with only derny-paced times is left out.
        foreach (var query in new[] { $"category={category}", $"category={category}&facilityId={PublicStatisticsTestHost.Facility}" })
        {
            var times = (await Get(client, query)).Times;
            Assert.Equal(["Unpaced", "Paced best"], times.Select(row => row.ProfileName));
            Assert.Equal([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12)], times.Select(row => row.Duration));
        }
        if (category == "lap")
        {
            // Lap totals still count derny-paced laps.
            var laps = (await Get(client, "category=laps")).Laps;
            Assert.Equal(2, laps.Single(row => row.ProfileName == "Paced best").LapCount);
            Assert.Equal(1, laps.Single(row => row.ProfileName == "Only paced").LapCount);
        }
    }

    [Theory]
    [InlineData("lap")]
    [InlineData("200m")]
    public async Task Groups_RankOnlyTheGroupsRidersAtTheirRaceAge(string category) => await AssertGroups(category, postgres: false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_GroupsRankOnlyTheGroupsRidersAtTheirRaceAge()
    {
        await AssertGroups("lap", postgres: true);
        await AssertGroups("200m", postgres: true);
    }

    /// <summary>
    /// Gendered and age-grouped boards (docs/ranking-groups-plan.md): only riders with the detail a filter needs, and
    /// each result at the rider's race age in its UTC year, for times (both probe paths) and lap totals.
    /// </summary>
    private static async Task AssertGroups(string category, bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config(ItemName(category));
        // Race ages in 2026: Anna 46, Carl 36, Dora 42; Anna was 39 in 2019.
        var anna = Grouped("Anna", RankingGroups.Female, 1980);
        var bea = Grouped("Bea", RankingGroups.Female, null);
        var carl = Grouped("Carl", RankingGroups.Male, 1990);
        var dora = Grouped("Dora", null, 1984);
        var hidden = Grouped("Hidden", RankingGroups.Female, 1980, isPublic: false);
        var annaIn2019 = InYear(Entry(config, anna, 8), 2019);
        await host.SeedAsync(Entry(config, anna, 10), annaIn2019, Entry(config, bea, 9), Entry(config, carl, 11),
            Entry(config, dora, 12), Entry(config, hidden, 1));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        async Task<List<(string, double)>> Times(string query) =>
            (await Get(client, $"category={category}&{query}")).Times.Select(row => (row.ProfileName, row.Duration.TotalSeconds)).ToList();
        Assert.Equal([("Anna", 8), ("Bea", 9)], await Times("gender=Female"));
        Assert.Equal([("Carl", 11)], await Times("gender=Male"));
        Assert.Equal([("Anna", 10)], await Times("gender=Female&ageGroup=40-49"));
        Assert.Equal([("Anna", 8), ("Carl", 11)], await Times("ageGroup=30-39"));
        Assert.Equal([("Anna", 10), ("Dora", 12)], await Times($"ageGroup=40-49&facilityId={PublicStatisticsTestHost.Facility}"));
        Assert.Empty(await Times("ageGroup=junior"));
        if (postgres)
        {
            // Each per-rider LIMIT 1 probe bounds time_end itself, which PostgreSQL checks inside the best-time index.
            // An expression over it (its year minus the birth year) reads the row of every entry the probe walks past.
            var probes = host.Sql.Commands.Select(command => command.Text)
                .Where(text => text.Contains("birth_date", StringComparison.Ordinal) && text.Contains("make_timestamptz", StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(probes);
            Assert.All(probes, probe =>
            {
                Assert.Contains("LIMIT 1", probe, StringComparison.Ordinal);
                Assert.Matches(@"time_end >= make_timestamptz\(", probe);
                Assert.Matches(@"time_end < make_timestamptz\(", probe);
                Assert.DoesNotMatch(@"date_part\('year', \w+\.time_end", probe);
                Assert.DoesNotContain("ROW_NUMBER()", probe, StringComparison.OrdinalIgnoreCase);
            });
            // Sorting and hash joins are off right before every age-group probe, so PostgreSQL walks the ordered index
            // instead of sorting a rider's history or hashing every entry, and only for that transaction.
            var commands = host.Sql.Commands.Select(command => command.Text).ToList();
            Assert.All(probes, probe => Assert.Equal(
                "SET LOCAL enable_sort = off; SET LOCAL enable_incremental_sort = off; SET LOCAL enable_hashjoin = off; SET LOCAL jit = off",
                commands[commands.IndexOf(probe) - 1]));
            Assert.Equal(probes.Count, commands.Count(text => text.StartsWith("SET ", StringComparison.Ordinal)));
        }
        // The open board is unchanged by the groups.
        Assert.Equal(["Anna", "Bea", "Carl", "Dora"], (await Get(client, $"category={category}")).Times.Select(row => row.ProfileName));

        if (category == "lap")
        {
            async Task<List<(string, long)>> Laps(string query) =>
                (await Get(client, $"category=laps&{query}")).Laps.Select(row => (row.ProfileName, row.LapCount)).OrderBy(row => row.ProfileName).ToList();
            Assert.Equal([("Anna", 2L), ("Bea", 1L)], await Laps("gender=Female"));
            Assert.Equal([("Anna", 1L), ("Carl", 1L)], await Laps("ageGroup=30-39"));
            Assert.Equal([("Anna", 1L), ("Dora", 1L)], await Laps("ageGroup=40-49"));
        }
    }

    [Theory]
    [InlineData("lap")]
    [InlineData("200m")]
    public async Task AgeGroups_SplitExactlyAtTheUtcNewYear(string category) => await AssertAgeGroupEdges(category, postgres: false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_AgeGroupsSplitExactlyAtTheUtcNewYear()
    {
        await AssertAgeGroupEdges("lap", postgres: true);
        await AssertAgeGroupEdges("200m", postgres: true);
    }

    private static async Task AssertAgeGroupEdges(string category, bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config(ItemName(category));
        // Race age 39 through 2024 and 40 from 2025; the oldest group has no upper age.
        var (rider, oldest) = (Grouped("Rider", null, 1985), Grouped("Oldest", null, 1900));
        var newYear = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await host.SeedAsync(EndingAt(Entry(config, rider, 11), newYear.AddMilliseconds(-1)), EndingAt(Entry(config, rider, 10), newYear),
            Entry(config, oldest, 30));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        async Task<List<(string, double)>> Times(string group) =>
            (await Get(client, $"category={category}&ageGroup={group}")).Times.Select(row => (row.ProfileName, row.Duration.TotalSeconds)).ToList();
        Assert.Equal([("Rider", 11)], await Times("30-39"));
        Assert.Equal([("Rider", 10)], await Times("40-49"));
        Assert.Empty(await Times("50-59"));
        Assert.Equal([("Oldest", 30)], await Times("70%2B"));
    }

    private static StatisticsEntry EndingAt(StatisticsEntry entry, DateTime end)
    {
        (entry.TimeStart, entry.TimeEnd) = (end - entry.Duration, end);
        return entry;
    }

    // Late-December birthdays: race age counts the calendar year, not whether the birthday has passed.
    private static StatsProfile Grouped(string name, string? gender, int? birthYear, bool isPublic = true) =>
        new()
        {
            UserId = Guid.NewGuid(), ProfileName = name, IsPublic = isPublic, Gender = gender,
            BirthDate = birthYear is { } year ? new DateOnly(year, 12, 31) : null,
        };

    private static StatisticsEntry InYear(StatisticsEntry entry, int year)
    {
        entry.TimeStart = entry.TimeStart.AddYears(year - entry.TimeStart.Year);
        entry.TimeEnd = entry.TimeEnd.AddYears(year - entry.TimeEnd.Year);
        return entry;
    }

    [Fact]
    public async Task Laps_CountOnlyValidLapsAcrossTransponders() => await AssertLaps(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_LapAggregationIsBounded() => await AssertLaps(true);

    private static async Task AssertLaps(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var lap = Config("Lap");
        var sprint = Config("200m");
        var profile = Profile("Shared name");
        var sameName = Profile("Shared name");
        var invalid = Entry(lap, profile, 1);
        invalid.IsValid = false;
        invalid.InvalidReason = StatisticsEntryInvalidReason.BelowMinimumDuration;
        await host.SeedAsync(Entry(lap, profile, 10), Entry(lap, profile, 11, PublicStatisticsTestHost.OtherFacility),
            Entry(lap, profile, 12), Entry(lap, sameName, 10), Entry(sprint, profile, 1),
            invalid, Entry(lap, null, 10), Entry(lap, Profile("Hidden", false), 10));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var result = await Get(client, "category=laps");
        Assert.Empty(result.Times);
        Assert.Equal(new long[] { 3, 1 }, result.Laps.Select(row => row.LapCount));
        Assert.Equal(750, result.Laps[0].TotalDistanceMetres);
        Assert.Equal(2, (await Get(client, $"category=laps&facilityId={PublicStatisticsTestHost.Facility}")).Laps[0].LapCount);
        using var response = await client.GetAsync(HallOfFameQuery.Path + "?category=laps");
        var json = await response.Content.ReadAsStringAsync();
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.DoesNotContain("userId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("transponder", json, StringComparison.OrdinalIgnoreCase);
        if (postgres)
            Assert.Contains(host.Sql.Commands, command => command.Text.Contains("GROUP BY s.stats_profile_user_id")
                && !command.Text.Contains("profile_name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Times_TiesUseCompletionThenEntryIdAndDistinctProfilesNotNames()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var config = Config("Lap");
        var profile = Profile("Same");
        var first = Entry(config, profile, 10, id: Guid.Parse("10000000-0000-0000-0000-000000000001"));
        var second = Entry(config, profile, 10, PublicStatisticsTestHost.OtherFacility,
            Guid.Parse("20000000-0000-0000-0000-000000000001"));
        var other = Entry(config, Profile("Same"), 10);
        await host.SeedAsync(first, second, other);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var result = await Get(client, "");
        Assert.Equal(2, result.Times.Count);
        Assert.All(result.Times, row => Assert.Equal("Same", row.ProfileName));
        Assert.All(result.Times, row => Assert.Equal(PublicStatisticsTestHost.Facility, row.FacilityId));
    }

    [Fact]
    public async Task Cutoffs_AreExactlyTenAndDeterministicForBothModes() => await AssertCutoffs(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_CutoffsAreExactlyTenAndDeterministicForBothModes() => await AssertCutoffs(true);

    private static async Task AssertCutoffs(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config("Lap");
        var entries = new List<StatisticsEntry>();
        for (var index = 1; index <= 12; index++)
        {
            var profile = Profile("Profile " + index);
            for (var lap = 0; lap < index; lap++)
                entries.Add(Entry(config, profile, 10, id: Guid.Parse($"{index:x8}-{lap:x4}-0000-0000-000000000001")));
        }
        await host.SeedAsync(entries.AsEnumerable().Reverse().Cast<object>().ToArray());
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var times = (await Get(client, "category=lap")).Times;
        Assert.Equal(Enumerable.Range(1, 10).Select(index => "Profile " + index), times.Select(row => row.ProfileName));
        var laps = (await Get(client, "category=laps")).Laps;
        Assert.Equal(Enumerable.Range(3, 10).Reverse().Select(index => (long)index), laps.Select(row => row.LapCount));
        Assert.All(laps, row => Assert.Equal(row.LapCount * 250d, row.TotalDistanceMetres));
    }

    [Fact]
    public async Task LapDistance_RankingAndSnapshots() => await AssertVariableLaps(false);

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_LapDistance_RankingAndSnapshots() => await AssertVariableLaps(true);

    private static async Task AssertVariableLaps(bool postgres)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres);
        var config = Config("Lap");
        config.StatisticsItem.DistanceMode = StatisticsDistanceMode.CourseLayout;
        config.StatisticsItem.Distance = 0;
        var first = Profile("First");
        var second = Profile("Second");
        await host.SeedAsync(
            Entry(config, first, 20, distance: 250),
            Entry(config, first, 24, PublicStatisticsTestHost.OtherFacility, distance: 333.33),
            Entry(config, second, 21, distance: 333.33),
            Entry(config, second, 25, PublicStatisticsTestHost.OtherFacility, distance: 250),
            Entry(config, Profile("Shorter but slower"), 19, distance: 250));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        var global = (await Get(client, "category=lap")).Times;
        Assert.Equal(new[] { "Second", "First", "Shorter but slower" }, global.Select(row => row.ProfileName));
        Assert.Equal(TimeSpan.FromSeconds(21), global[0].Duration);
        Assert.Equal(333.33 / 21, global[0].SpeedMetresPerSecond, 8);
        Assert.Equal(TimeSpan.FromSeconds(24), global[1].Duration);
        Assert.Equal(333.33 / 24, global[1].SpeedMetresPerSecond, 8);
        Assert.Equal(PublicStatisticsTestHost.OtherFacility, global[1].FacilityId);
        Assert.Equal(TimeSpan.FromSeconds(19), global[2].Duration);
        Assert.True(global[0].SpeedMetresPerSecond > global[2].SpeedMetresPerSecond);

        var filtered = (await Get(client, $"category=lap&facilityId={PublicStatisticsTestHost.Facility}")).Times;
        Assert.Equal(new[] { "Shorter but slower", "First", "Second" }, filtered.Select(row => row.ProfileName));
        Assert.Equal(new[] { TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(21) }, filtered.Select(row => row.Duration));
        Assert.All(filtered, row => Assert.Equal(PublicStatisticsTestHost.Facility, row.FacilityId));

        var laps = (await Get(client, "category=laps")).Laps;
        Assert.Equal(3, laps.Count);
        Assert.All(laps.Where(row => row.ProfileName != "Shorter but slower"), row =>
            { Assert.Equal(2, row.LapCount); Assert.Equal(583.33, row.TotalDistanceMetres, 8); });
        Assert.Equal(250, Assert.Single(laps, row => row.ProfileName == "Shorter but slower").TotalDistanceMetres);
        var facilityLaps = (await Get(client, $"category=laps&facilityId={PublicStatisticsTestHost.Facility}")).Laps;
        Assert.Equal(3, facilityLaps.Count);
        Assert.Equal(250, Assert.Single(facilityLaps, row => row.ProfileName == "First").TotalDistanceMetres);
        Assert.Equal(333.33, Assert.Single(facilityLaps, row => row.ProfileName == "Second").TotalDistanceMetres, 8);
        Assert.All(facilityLaps, row => Assert.Equal(1, row.LapCount));
        if (postgres)
        {
            // All-time lap totals read the trigger-kept running totals, never a pass over every lap entry.
            Assert.Contains(host.Sql.Commands, command => command.Text.Contains("statistics_entry_total", StringComparison.Ordinal)
                && command.Text.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase)
                && command.Text.Contains("SUM(", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(host.Sql.Commands, command => command.Text.Contains("FROM statistics.statistics_entry AS", StringComparison.Ordinal)
                && command.Text.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task CourseLayoutLaps_MissingSnapshotIsConflict()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var unsnapshotted = Entry(Config("Lap"), Profile("Rider"), 20);
        unsnapshotted.DistanceMetres = null;
        await host.SeedAsync(unsnapshotted);
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        using var response = await client.GetAsync(HallOfFameQuery.Path + "?category=laps");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("category=Unknown")]
    [InlineData("category=-lap")]
    [InlineData("category=")]
    [InlineData("category=lap&category=laps")]
    [InlineData("facilityId=")]
    [InlineData("facilityId=00000000-0000-0000-0000-000000000000")]
    [InlineData("facilityId=no")]
    [InlineData("limit=100")]
    [InlineData("sport=")]
    [InlineData("sport=Track-Cycling")]
    [InlineData("gender=Other")]
    [InlineData("gender=female")]
    [InlineData("gender=")]
    [InlineData("ageGroup=35-39")]
    [InlineData("ageGroup=")]
    [InlineData("ageGroup=senior&ageGroup=junior")]
    public async Task RejectsInvalidQueries(string query)
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        using var response = await client.GetAsync(HallOfFameQuery.Path + "?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Definitions_DistinguishMissingAndEmpty()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        var facility = $"facilityId={PublicStatisticsTestHost.Facility}";
        Assert.False((await Get(client, facility)).IsAvailable);
        // A layout-distance item off the lap line, or a fixed-distance item on it, is not the lap.
        await host.SeedAsync(WithPoints(Config("Lap"), PublicStatisticsTestHost.Start, PublicStatisticsTestHost.Start));
        await host.SeedAsync(WithPoints(Config("Round"), PublicStatisticsTestHost.LapLine, PublicStatisticsTestHost.LapLine));
        Assert.False((await Get(client, facility)).IsAvailable);
        // The layout-distance item looping on the lap line is.
        await host.SeedAsync(Config("Lap"));
        Assert.True((await Get(client, facility)).IsAvailable);
        Assert.Empty((await Get(client, facility)).Times);
    }

    [Fact]
    public async Task Categories_RankTheItemCarryingTheSlug()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var named = Config("Flying 200");
        var ranked = Config("200 m flying");
        ranked.StatisticsItem.HallOfFameCategory = "200m";
        var kilo = Config("Kilo");
        kilo.StatisticsItem.HallOfFameCategory = "kilo";
        await host.SeedAsync(Entry(named, Profile("Named only"), 10), Entry(ranked, Profile("Ranked"), 12), Entry(kilo, Profile("Kilo rider"), 50));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal("Ranked", Assert.Single((await Get(client, "category=200m")).Times).ProfileName);
        // Any slug an item carries is a category, beyond the tabs the page offers today.
        Assert.Equal("Kilo rider", Assert.Single((await Get(client, "category=kilo")).Times).ProfileName);
        Assert.False((await Get(client, "category=1000m")).IsAvailable);
    }

    [Fact]
    public async Task Categories_AreListedPerSport()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        host.Courses.Sports[PublicStatisticsTestHost.OtherFacility] = SportType.LongTrackSkating;
        var everySport = Config("200m");
        everySport.StatisticsItem.Distance = 200;
        var cyclingKilo = WithSport(Config("1000m"), SportType.TrackCycling);
        cyclingKilo.StatisticsItem.Distance = 1000;
        var skatingKilo = WithSport(Config("1000m"), SportType.LongTrackSkating);
        skatingKilo.StatisticsItem.Distance = 1000;
        var skating500 = WithSport(Config("500m"), SportType.LongTrackSkating);
        skating500.StatisticsItem.Distance = 500;
        await host.SeedAsync(everySport, cyclingKilo, skatingKilo, Entry(skating500, Profile("Skater"), 40, PublicStatisticsTestHost.OtherFacility));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        var cycling = await Categories(client, "");
        Assert.Equal("TrackCycling", cycling.Sport);
        Assert.Equal(["lap", "200m", "1000m", "laps"], cycling.Categories);
        var skating = await Categories(client, "sport=LongTrackSkating");
        Assert.Equal("LongTrackSkating", skating.Sport);
        Assert.Equal(["lap", "200m", "500m", "1000m", "laps"], skating.Categories);
        // Without a sport, a facility's categories are those of its current sport.
        Assert.Equal("LongTrackSkating", (await Categories(client, $"facilityId={PublicStatisticsTestHost.OtherFacility}")).Sport);
        foreach (var invalid in new[] { "sport=Curling", "sport=trackcycling", "category=lap", "sport=Running&sport=Other" })
        {
            using var response = await client.GetAsync(HallOfFameQuery.CategoriesPath + "?" + invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task Times_RankTheSportsItemAndCompareOnlyFacilitiesOfThatSport()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        host.Courses.Sports[PublicStatisticsTestHost.OtherFacility] = SportType.LongTrackSkating;
        var cycling = WithSport(Config("1000m"), SportType.TrackCycling);
        var skating = WithSport(Config("1000m"), SportType.LongTrackSkating);
        var everySport = Config("lap-time");
        await host.SeedAsync(Entry(cycling, Profile("Cyclist"), 50), Entry(skating, Profile("Skater"), 55, PublicStatisticsTestHost.OtherFacility),
            Entry(everySport, Profile("Rider here"), 20), Entry(everySport, Profile("Skater there"), 18, PublicStatisticsTestHost.OtherFacility));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);

        Assert.Equal("Cyclist", Assert.Single((await Get(client, "category=1000m")).Times).ProfileName);
        Assert.Equal("Skater", Assert.Single((await Get(client, "category=1000m&sport=LongTrackSkating")).Times).ProfileName);
        // A facility's board ranks its own sport's item.
        Assert.Equal("Skater", Assert.Single((await Get(client, $"category=1000m&facilityId={PublicStatisticsTestHost.OtherFacility}")).Times).ProfileName);
        // An item for every sport ranks per sport, at the facilities currently in it.
        Assert.Equal("Rider here", Assert.Single((await Get(client, "category=lap-time")).Times).ProfileName);
        Assert.Equal("Skater there", Assert.Single((await Get(client, "category=lap-time&sport=LongTrackSkating")).Times).ProfileName);
        Assert.False((await Get(client, "category=1000m&sport=Running")).IsAvailable);
        using var unknown = await client.GetAsync(HallOfFameQuery.Path + "?category=1000m&sport=Curling");
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    private static SimpleStatisticsItemConfig WithSport(SimpleStatisticsItemConfig config, SportType sport)
    {
        config.StatisticsItem.Sport = sport;
        return config;
    }

    private static async Task<HallOfFameCategoriesDTO> Categories(HttpClient client, string query)
    {
        using var response = await client.GetAsync(HallOfFameQuery.CategoriesPath + "?" + query);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<HallOfFameCategoriesDTO>())!;
    }

    [Fact]
    public async Task Laps_FollowEachFacilitysLayoutLapLine()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        var otherLine = Guid.NewGuid();
        host.Courses.Lines[PublicStatisticsTestHost.OtherFacility] = [otherLine];
        var lap = Config("Lap");
        var oval = WithPoints(Config("Lap"), otherLine, otherLine);
        oval.StatisticsItem = lap.StatisticsItem;
        await host.SeedAsync(Entry(lap, Profile("Velodrome"), 20),
            Entry(oval, Profile("Oval"), 30, PublicStatisticsTestHost.OtherFacility));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        // One lap item shared by both layouts: all-facility boards rank both.
        Assert.Equal(["Oval", "Velodrome"], (await Get(client, "category=laps")).Laps.Select(row => row.ProfileName).Order());

        Assert.Equal("Velodrome", Assert.Single((await Get(client, $"category=lap&facilityId={PublicStatisticsTestHost.Facility}")).Times).ProfileName);
        Assert.Equal("Oval", Assert.Single((await Get(client, $"category=lap&facilityId={PublicStatisticsTestHost.OtherFacility}")).Times).ProfileName);

        // Facilities unreachable: the lap cannot be resolved now.
        host.Courses.Failure = new HttpRequestException("down");
        using var unavailable = await client.GetAsync(HallOfFameQuery.Path + $"?category=lap&facilityId={PublicStatisticsTestHost.Facility}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
    }

    private static SimpleStatisticsItemConfig WithPoints(SimpleStatisticsItemConfig config, Guid start, Guid end)
    {
        config.CoursePointStart = start;
        config.CoursePointEnd = end;
        return config;
    }

    [Fact]
    public async Task Leaderboards_AreReusedWithinTheCacheWindowPerCategoryAndFacility()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(hallOfFameCacheSeconds: 300);
        var lap = Config("Lap");
        var profile = Profile("Rider");
        await host.SeedAsync(Entry(lap, profile, 20));
        using var client = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single((await Get(client, "category=lap")).Times).Duration);
        Assert.Equal(1, Assert.Single((await Get(client, "category=laps")).Laps).LapCount);

        await host.MutateAsync(storage =>
        {
            storage.Attach(lap);
            storage.Attach(profile);
            storage.Add(Entry(lap, profile, 15));
            return Task.CompletedTask;
        });
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.Single((await Get(client, "category=lap")).Times).Duration);
        Assert.Equal(1, Assert.Single((await Get(client, "category=laps")).Laps).LapCount);
        // A different facility selection is its own leaderboard.
        Assert.Equal(2, Assert.Single((await Get(client, $"category=laps&facilityId={PublicStatisticsTestHost.Facility}")).Laps).LapCount);

        // A profile visibility change evicts cached leaderboards at once.
        using var admin = host.App.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Test-Role", "statistics-admin");
        using var hide = await admin.PutAsJsonAsync($"/api/statistics/profiles/{profile.UserId}",
            new UpdateStatsProfileRequest("Rider", false));
        Assert.Equal(HttpStatusCode.OK, hide.StatusCode);
        Assert.Empty((await Get(client, "category=lap")).Times);
        Assert.Empty((await Get(client, "category=laps")).Laps);
    }

    private static async Task<HallOfFameDTO> Get(HttpClient client, string query)
    {
        using var response = await client.GetAsync(HallOfFameQuery.Path + "?" + query);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<HallOfFameDTO>())!;
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task PostgreSql_RunningTotalsFollowEveryEntryWrite()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        var config = Config("Lap");
        var first = Profile("First");
        var second = Profile("Second");
        Guid moved = Guid.NewGuid(), invalidated = Guid.NewGuid(), reassigned = Guid.NewGuid(), deleted = Guid.NewGuid();
        await host.SeedAsync(
            Entry(config, first, 20),
            Entry(config, first, 21, distance: 250),
            Entry(config, first, 22, id: moved, distance: 260.5),
            Entry(config, first, 23, id: invalidated, distance: 0),
            Entry(config, second, 24, id: reassigned, distance: 333.33),
            Entry(config, second, 25, id: deleted),
            Entry(config, null, 26));
        await AssertTotalsMatchEntriesAsync(host);
        await AssertHoursMatchEntriesAsync(host);

        // Set-based and single-row writes of every kind the recompute, validity and ownership paths make.
        await host.MutateAsync(async storage =>
        {
            await storage.Database.ExecuteSqlRawAsync(
                "INSERT INTO statistics.statistics_facility (id) VALUES ({0}) ON CONFLICT DO NOTHING; " +
                "UPDATE statistics.statistics_entry SET facility_key = (SELECT key FROM statistics.statistics_facility WHERE id = {0}), " +
                "distance_metres = 300 WHERE id = {1}",
                PublicStatisticsTestHost.OtherFacility, moved);
            await storage.Database.ExecuteSqlRawAsync(
                "UPDATE statistics.statistics_entry SET is_valid = FALSE, invalid_reason = 0 WHERE id = {0}", invalidated);
            await storage.Database.ExecuteSqlRawAsync(
                "UPDATE statistics.statistics_entry SET stats_profile_user_id = {0} WHERE id = {1}", first.UserId, reassigned);
            await storage.Database.ExecuteSqlRawAsync("DELETE FROM statistics.statistics_entry WHERE id = {0}", deleted);
            // An entry moves to another hour: one hour loses it, the other gains it.
            await storage.Database.ExecuteSqlRawAsync(
                "UPDATE statistics.statistics_entry SET time_end = time_end + interval '2 hours' WHERE duration = interval '20 seconds'");
            await storage.Database.ExecuteSqlRawAsync("UPDATE statistics.statistics_entry SET distance_metres = distance_metres");
        });
        await AssertTotalsMatchEntriesAsync(host);
        await AssertHoursMatchEntriesAsync(host);

        var laps = (await Get(host.App.CreateClient(), "category=laps")).Laps;
        var lapper = Assert.Single(laps);
        Assert.Equal(("First", 4L), (lapper.ProfileName, lapper.LapCount));
        Assert.Equal(250 + 250 + 300 + 333.33, lapper.TotalDistanceMetres, 8);

        await host.MutateAsync(storage => storage.Database.ExecuteSqlRawAsync("DELETE FROM statistics.statistics_entry"));
        await AssertTotalsMatchEntriesAsync(host);
        await AssertHoursMatchEntriesAsync(host);
    }

    /// <summary>The trigger-kept totals equal a fresh aggregate of the valid, profile-linked entries.</summary>
    private static Task AssertTotalsMatchEntriesAsync(PublicStatisticsTestHost host) => host.MutateAsync(async storage =>
    {
        var entries = await storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => entry.IsValid && entry.StatsProfileUserId != null).ToListAsync();
        var expected = entries
            .GroupBy(entry => (entry.StatisticsItemKey, User: entry.StatsProfileUserId!.Value, entry.FacilityKey))
            .Select(group => (group.Key.StatisticsItemKey, group.Key.User, group.Key.FacilityKey, (long)group.Count(),
                (long)group.Count(entry => entry.DistanceMetres is null),
                (long)group.Count(entry => entry.DistanceMetres is > 0 and <= double.MaxValue),
                Math.Round(group.Where(entry => entry.DistanceMetres is > 0 and <= double.MaxValue).Sum(entry => entry.DistanceMetres!.Value), 6),
                (long)group.Count(entry => entry.DistanceMetres is { } d && !(d > 0 && d <= double.MaxValue))))
            .OrderBy(row => row.Item1).ThenBy(row => row.Item2).ThenBy(row => row.Item3).ToList();
        var actual = (await storage.Set<StatisticsEntryTotal>().AsNoTracking().Where(total => total.EntryCount != 0).ToListAsync())
            .Select(total => (total.StatisticsItemKey, total.StatsProfileUserId, total.FacilityKey, total.EntryCount,
                total.NullDistanceCount, total.PositiveDistanceCount, Math.Round((double)total.PositiveDistanceSum, 6), total.BadDistanceCount))
            .OrderBy(row => row.Item1).ThenBy(row => row.Item2).ThenBy(row => row.Item3).ToList();
        Assert.Equal(expected, actual);
    });

    /// <summary>The trigger-kept hours equal a fresh per-hour aggregate and best entry of the valid, profile-linked entries.</summary>
    private static Task AssertHoursMatchEntriesAsync(PublicStatisticsTestHost host) => host.MutateAsync(async storage =>
    {
        var entries = await storage.Set<StatisticsEntry>().AsNoTracking()
            .Where(entry => entry.IsValid && entry.StatsProfileUserId != null).ToListAsync();
        var expected = entries
            .GroupBy(entry => (entry.StatisticsItemKey, entry.FacilityKey,
                Hour: new DateTime(entry.TimeEnd.Ticks - entry.TimeEnd.Ticks % TimeSpan.TicksPerHour, DateTimeKind.Utc),
                User: entry.StatsProfileUserId!.Value))
            .Select(group =>
            {
                return (group.Key.StatisticsItemKey, group.Key.FacilityKey, group.Key.Hour, group.Key.User, (long)group.Count(),
                    (long)group.Count(entry => entry.DistanceMetres is null),
                    (long)group.Count(entry => entry.DistanceMetres is > 0 and <= double.MaxValue),
                    Math.Round(group.Where(entry => entry.DistanceMetres is > 0 and <= double.MaxValue).Sum(entry => entry.DistanceMetres!.Value), 6),
                    (long)group.Count(entry => entry.DistanceMetres is { } d && !(d > 0 && d <= double.MaxValue)));
            })
            .OrderBy(row => row.Item1).ThenBy(row => row.Item2).ThenBy(row => row.Item3).ThenBy(row => row.Item4).ToList();
        var actual = (await storage.Set<StatisticsEntryHour>().AsNoTracking().ToListAsync())
            .Select(hour => (hour.StatisticsItemKey, hour.FacilityKey, hour.HourStart.ToUniversalTime(), hour.StatsProfileUserId, hour.EntryCount,
                hour.NullDistanceCount, hour.PositiveDistanceCount, Math.Round((double)hour.PositiveDistanceSum, 6), hour.BadDistanceCount))
            .OrderBy(row => row.Item1).ThenBy(row => row.Item2).ThenBy(row => row.Item3).ThenBy(row => row.Item4).ToList();
        Assert.Equal(expected, actual);
    });

    private static StatsProfile Profile(string name, bool isPublic = true) =>
        new() { UserId = Guid.NewGuid(), ProfileName = name, IsPublic = isPublic };

    /// <summary>The item a category ranks: the lap for the lap categories, else the item carrying the slug.</summary>
    private static string ItemName(string category) => HallOfFameQuery.IsLapCategory(category) ? "Lap" : category;

    /// <summary>"Lap" is a lap configuration (lap line to itself); other names carry their name as Hall of Fame category.</summary>
    private static SimpleStatisticsItemConfig Config(string name)
    {
        var lap = name == "Lap";
        return new()
        {
            Id = Guid.NewGuid(),
            // The lap item always takes its distance from the layout.
            StatisticsItem = new()
            {
                Id = Guid.NewGuid(), Name = name, Distance = lap ? 0 : 250,
                DistanceMode = lap ? StatisticsDistanceMode.CourseLayout : StatisticsDistanceMode.Fixed,
                HallOfFameCategory = !lap && HallOfFameQuery.IsCategorySlug(name) ? name : null
            },
            CoursePointStart = lap ? PublicStatisticsTestHost.LapLine : PublicStatisticsTestHost.Start,
            CoursePointEnd = lap ? PublicStatisticsTestHost.LapLine : PublicStatisticsTestHost.End
        };
    }

    private static StatisticsEntry Entry(SimpleStatisticsItemConfig config, StatsProfile? profile, int seconds, Guid? facility = null, Guid? id = null, double? distance = null) =>
        new()
        {
            Id = id ?? Guid.NewGuid(), StatisticsItem = config.StatisticsItem, StatisticsItemConfig = config,
            StatsProfile = profile, TransponderId = Guid.NewGuid(), Duration = TimeSpan.FromSeconds(seconds),
            Speed = (distance ?? 250d) / seconds,
            // Laps record the layout distance as their snapshot.
            DistanceMetres = distance ?? (config.StatisticsItem.DistanceMode == StatisticsDistanceMode.CourseLayout ? 250 : null), Facility = new() { Id = facility ?? PublicStatisticsTestHost.Facility },
            TimeStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            TimeEnd = new DateTime(2026, 1, 1, 0, 0, seconds, DateTimeKind.Utc)
        };
}
