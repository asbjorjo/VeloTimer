using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Periods left out of leaderboards (api/statistics-leaderboard-exclusions-contract.md): facility.manage on the facility only.</summary>
public sealed class LeaderboardExclusionEndpointTests
{
    private static readonly Guid Admin = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 17, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(15);

    private static string Url(Guid facility, Guid? id = null) =>
        $"/api/statistics/admin/facilities/{facility:D}/leaderboard-exclusions" + (id is { } exclusion ? $"/{exclusion:D}" : "");

    private static SaveLeaderboardExclusionDTO Race(DateTimeOffset start, double hours = 2, string reason = "Club championship") =>
        new(LeaderboardExclusionKind.Race, reason, start, start.AddHours(hours));

    private static HttpClient Client(PublicStatisticsTestHost host, string permission, Guid facility)
    {
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        client.DefaultRequestHeaders.Add("X-Test-Subject", Admin.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"{permission}|{AccessObjectTypes.Facility}|{facility:D}");
        return client;
    }

    /// <summary>The spans queued since the last call, oldest first, each tracked as a job of the period.</summary>
    private static async Task<List<(DateTimeOffset From, DateTimeOffset To)>> TakeQueuedAsync(PublicStatisticsTestHost host, Guid? period = null)
    {
        List<(DateTimeOffset, DateTimeOffset)> spans = [];
        await host.MutateAsync(async storage =>
        {
            foreach (var request in await storage.Set<RecomputeRequest>().OrderBy(r => r.Id).ToListAsync())
            {
                Assert.Equal((PublicStatisticsTestHost.Facility, RecomputeReason.Configuration), (request.FacilityId, request.Reason));
                var job = await storage.Set<RecomputeJob>().SingleAsync(j => j.Id == request.CausationId);
                Assert.Equal((RecomputeJobTrigger.LeaderboardExclusion, Admin), (job.Trigger, job.RequestedByUserId));
                if (period is { } id) Assert.Equal(id, job.CausationId);
                spans.Add((new(request.FromUtc!.Value.ToUniversalTime()), new(request.ToUtc!.Value.ToUniversalTime())));
                storage.Remove(request);
            }
        });
        return spans;
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task FacilityAdminAddsChangesAndRemovesAPeriodAndEachChangeQueuesItsSpan()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        using var client = Client(host, AccessPermissions.FacilityManage, PublicStatisticsTestHost.Facility);
        var url = Url(PublicStatisticsTestHost.Facility);
        // Local offsets are stored as UTC and the reason is trimmed.
        using var response = await client.PostAsJsonAsync(url, Race(Start.ToOffset(TimeSpan.FromHours(1)), reason: "  Club championship "));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var added = (await response.Content.ReadFromJsonAsync<LeaderboardExclusionDTO>())!;
        Assert.Equal((LeaderboardExclusionKind.Race, "Club championship", Start, Start.AddHours(2)),
            (added.Kind, added.Reason, added.StartsAtUtc, added.EndsAtUtc));
        Assert.Equal([(Start - Margin, Start.AddHours(2) + Margin)], await TakeQueuedAsync(host, added.Id));

        // Only the reason: the same results stay out, so nothing is recomputed.
        await Put(Race(Start, reason: "Club championship, scratch race"));
        Assert.Empty(await TakeQueuedAsync(host));
        // Overlapping the old period: one span over both. Clear of it: one span each.
        await Put(Race(Start.AddHours(1)));
        Assert.Equal([(Start - Margin, Start.AddHours(3) + Margin)], await TakeQueuedAsync(host, added.Id));
        await Put(Race(Start.AddDays(-3)));
        Assert.Equal([(Start.AddHours(1) - Margin, Start.AddHours(3) + Margin), (Start.AddDays(-3) - Margin, Start.AddDays(-3).AddHours(2) + Margin)],
            await TakeQueuedAsync(host, added.Id));

        // A planned race has nothing to recompute yet.
        using (var planned = await client.PostAsJsonAsync(url, Race(DateTimeOffset.UtcNow.AddDays(7), reason: "Planned")))
            Assert.Equal(HttpStatusCode.OK, planned.StatusCode);
        Assert.Empty(await TakeQueuedAsync(host));
        Assert.Equal(["Planned", "Club championship"], (await client.GetFromJsonAsync<LeaderboardExclusionsDTO>(url))!.Exclusions.Select(e => e.Reason));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Url(PublicStatisticsTestHost.Facility, added.Id))).StatusCode);
        Assert.Single(await TakeQueuedAsync(host, added.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(Url(PublicStatisticsTestHost.Facility, added.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PutAsJsonAsync(Url(PublicStatisticsTestHost.Facility, added.Id), Race(Start))).StatusCode);

        async Task Put(SaveLeaderboardExclusionDTO request)
        {
            using var changed = await client.PutAsJsonAsync(Url(PublicStatisticsTestHost.Facility, added.Id), request);
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            Assert.Equal(request.StartsAtUtc, (await changed.Content.ReadFromJsonAsync<LeaderboardExclusionDTO>())!.StartsAtUtc);
        }
    }

    [Fact]
    public async Task InvalidPeriodsAreRefusedPerField()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var client = Client(host, AccessPermissions.FacilityManage, PublicStatisticsTestHost.Facility);
        foreach (var (request, field, code) in new[]
                 {
                     (Race(Start) with { Kind = LeaderboardExclusionKind.None }, "kind", LeaderboardExclusionRules.Invalid),
                     (Race(Start) with { Kind = (LeaderboardExclusionKind)9 }, "kind", LeaderboardExclusionRules.Invalid),
                     (Race(Start, reason: " "), "reason", LeaderboardExclusionRules.Required),
                     (Race(Start, reason: new string('a', 201)), "reason", LeaderboardExclusionRules.TooLong),
                     (Race(Start, hours: 0), "endsAtUtc", LeaderboardExclusionRules.EndBeforeStart),
                     (Race(Start, hours: 24 * 31 + 1), "endsAtUtc", LeaderboardExclusionRules.TooLongPeriod),
                     (Race(DateTimeOffset.MinValue.AddMinutes(5)), "startsAtUtc", LeaderboardExclusionRules.Invalid),
                     (Race(new DateTimeOffset(2101, 1, 1, 0, 0, 0, TimeSpan.Zero)), "startsAtUtc", LeaderboardExclusionRules.Invalid)
                 })
        {
            using var response = await client.PostAsJsonAsync(Url(PublicStatisticsTestHost.Facility), request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
            Assert.Equal([code], problem.Errors[field]);
        }
    }

    [Fact]
    public async Task OtherFacilitiesOtherPermissionsAndAnonymousCallersAreRefused()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var admin = Client(host, AccessPermissions.FacilityManage, PublicStatisticsTestHost.Facility);
        var other = Url(PublicStatisticsTestHost.OtherFacility);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(other)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(other, Race(Start))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync($"{other}/{Guid.NewGuid()}", Race(Start))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.DeleteAsync($"{other}/{Guid.NewGuid()}")).StatusCode);
        using var displays = Client(host, AccessPermissions.DisplaysManage, PublicStatisticsTestHost.Facility);
        Assert.Equal(HttpStatusCode.Forbidden, (await displays.GetAsync(Url(PublicStatisticsTestHost.Facility))).StatusCode);
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url(PublicStatisticsTestHost.Facility))).StatusCode);
    }
}
