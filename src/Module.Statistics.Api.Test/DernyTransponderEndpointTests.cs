using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.Module.Statistics.Model;

namespace VeloTime.Module.Statistics.Api.Test;

/// <summary>Derny transponders per facility (api/statistics-derny-contract.md): facility.manage on the facility only.</summary>
public sealed class DernyTransponderEndpointTests
{
    private static string Url(Guid facility, Guid? transponder = null) =>
        $"/api/statistics/admin/facilities/{facility:D}/derny-transponders" + (transponder is { } id ? $"/{id:D}" : "");

    private static HttpClient Client(PublicStatisticsTestHost host, string permission, Guid facility)
    {
        var client = host.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "user");
        client.DefaultRequestHeaders.Add("X-Test-Subject", Guid.Parse("30000000-0000-0000-0000-000000000003").ToString());
        client.DefaultRequestHeaders.Add("X-Test-Grant", $"{permission}|{AccessObjectTypes.Facility}|{facility:D}");
        return client;
    }

    [PublicStatisticsPostgreSqlFact]
    public async Task FacilityAdminMarksAndUnmarksDernyTranspondersAndQueuesTheirHistory()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync(postgres: true);
        using var client = Client(host, AccessPermissions.FacilityManage, PublicStatisticsTestHost.Facility);
        var derny = Guid.NewGuid();

        Assert.Empty((await client.GetFromJsonAsync<DernyTranspondersDTO>(Url(PublicStatisticsTestHost.Facility)))!.Transponders);
        using (var added = await client.PutAsync(Url(PublicStatisticsTestHost.Facility, derny), null))
        {
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            Assert.Equal([derny], (await added.Content.ReadFromJsonAsync<DernyTranspondersDTO>())!.Transponders.Select(t => t.TransponderId));
        }
        // Idempotent: a second mark changes nothing and queues nothing more.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsync(Url(PublicStatisticsTestHost.Facility, derny), null)).StatusCode);
        await host.MutateAsync(async storage =>
        {
            var request = Assert.Single(await storage.Set<RecomputeRequest>().ToListAsync());
            Assert.Equal((derny, null, null, RecomputeReason.Configuration),
                (request.TransponderId, request.FromUtc, request.ToUtc, request.Reason));
            Assert.Equal(Guid.Parse("30000000-0000-0000-0000-000000000003"),
                (await storage.Set<DernyTransponder>().SingleAsync()).CreatedByUserId);
        });

        using (var removed = await client.DeleteAsync(Url(PublicStatisticsTestHost.Facility, derny)))
        {
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
            Assert.Empty((await removed.Content.ReadFromJsonAsync<DernyTranspondersDTO>())!.Transponders);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(Url(PublicStatisticsTestHost.Facility, derny))).StatusCode);
        // Unmarking is covered by the mark's request, still pending: tracked as a second job that queues nothing.
        await host.MutateAsync(async storage =>
        {
            Assert.Equal(1, await storage.Set<RecomputeRequest>().CountAsync());
            var jobs = await storage.Set<RecomputeJob>().OrderBy(job => job.CreatedAtUtc).ToListAsync();
            Assert.All(jobs, job => Assert.Equal((RecomputeJobTrigger.DernyTransponder, (Guid?)derny, (Guid?)derny),
                (job.Trigger, job.TransponderId, job.CausationId)));
            Assert.Equal([(1, 0), (0, 1)], jobs.Select(job => (job.TotalTransponders!.Value, job.CoveredTransponders)));
        });

        // Another facility is not theirs.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url(PublicStatisticsTestHost.OtherFacility))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PutAsync(Url(PublicStatisticsTestHost.OtherFacility, Guid.NewGuid()), null)).StatusCode);
    }

    [Fact]
    public async Task OtherFacilityPermissionsAndAnonymousCallersCannotReadDernies()
    {
        await using var host = await PublicStatisticsTestHost.CreateAsync();
        using var displays = Client(host, AccessPermissions.DisplaysManage, PublicStatisticsTestHost.Facility);
        Assert.Equal(HttpStatusCode.Forbidden, (await displays.GetAsync(Url(PublicStatisticsTestHost.Facility))).StatusCode);
        using var anonymous = PublicStatisticsDiscoveryTests.Anonymous(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url(PublicStatisticsTestHost.Facility))).StatusCode);
    }
}
