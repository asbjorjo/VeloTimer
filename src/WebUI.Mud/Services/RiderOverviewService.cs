using Microsoft.Extensions.Logging;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Composes the My riding overview (docs/rider-overview-plan.md) from the module reads the rider pages already use.
/// Cards load in parallel, each with its own timeout; a card that fails or times out comes back null and is named in
/// <see cref="RiderOverviewView.Failed"/>. Weeks and months follow the viewer's home facility's time zone, falling
/// back to their display time zone.
/// </summary>
public sealed class RiderOverviewService(
    IStatisticsClient statistics,
    IRiderSessionService sessions,
    ITransponderManagementService transponders,
    ITransponderStatusService transponderStatus,
    IAccessAdministrationService access,
    IHomeFacilityService homeFacility,
    IRankingProfileService ranking,
    IFacilityService facilities,
    IChallengesService challenges,
    IHttpContextAccessor http,
    ILogger<RiderOverviewService> logger,
    TimeProvider? timeProvider = null) : IRiderOverviewService
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    /// <summary>How long one card may take before the page shows it as unavailable.</summary>
    internal static readonly TimeSpan CardTimeout = TimeSpan.FromSeconds(5);

    public async Task<RiderOverviewView> GetAsync(Guid? riderId, string timeZone, CancellationToken cancellationToken = default)
    {
        var own = riderId is null;
        var now = time.GetUtcNow();
        var failed = new System.Collections.Concurrent.ConcurrentBag<string>();

        var home = Card(RiderOverviewSections.Setup, ct => homeFacility.GetAsync(ct), failed, cancellationToken);
        var zone = ZoneAsync(home, timeZone, cancellationToken);
        var live = Card(RiderOverviewSections.Live, ct => LiveAsync(riderId, now, ct), failed, cancellationToken);
        var totals = Card(RiderOverviewSections.Totals, async ct => await TotalsAsync(riderId, await zone, now, ct), failed, cancellationToken);
        var list = Card(RiderOverviewSections.Sessions,
            ct => sessions.ListAsync(riderId, null, null, null, 0, RiderOverviewSections.RecentSessions + 1, ct), failed, cancellationToken);
        var latest = Card(RiderOverviewSections.Sessions, async ct => (await list)?.Sessions.FirstOrDefault() is { } first
            ? await sessions.GetAsync(riderId, first.Id, ct) : null, failed, cancellationToken);
        var bests = Card(RiderOverviewSections.PersonalBests, ct => sessions.GetPersonalBestsAsync(riderId, ct), failed, cancellationToken);
        var owned = own ? Card(RiderOverviewSections.Transponders, ct => TranspondersAsync(now, ct), failed, cancellationToken) : Task.FromResult<IReadOnlyList<RiderOverviewTransponder>?>(null);
        var coaches = own ? Card(RiderOverviewSections.Coaches, ct => CoachesAsync(now, ct), failed, cancellationToken) : Task.FromResult<RiderOverviewCoaches?>(null);
        var coached = own ? Card(RiderOverviewSections.CoachedRiders, ct => CoachedAsync(now, RiderOverviewSections.MaxCoachedRiders, null, ct), failed, cancellationToken) : Task.FromResult<IReadOnlyList<RiderOverviewCoachedRider>?>(null);
        var rankingDetails = own ? Card(RiderOverviewSections.Setup, ct => ranking.GetAsync(ct), failed, cancellationToken) : Task.FromResult<Contracts.RankingProfileDTO?>(null);

        var takingPart = Card(RiderOverviewSections.Challenges, ct => challenges.ListTakingPartAsync(riderId, ct), failed, cancellationToken);
        var trophies = Card(RiderOverviewSections.Trophies, ct => challenges.ListTrophiesAsync(riderId, ct), failed, cancellationToken);

        await Task.WhenAll(home, live, totals, list, latest, bests, owned, coaches, coached, rankingDetails, takingPart, trophies);

        var homeId = await home;
        RiderOverviewSetup? setup = null;
        if (own && !failed.Contains(RiderOverviewSections.Setup) && await owned is { } ownedList)
            setup = new RiderOverviewSetup(ownedList.Count > 0, homeId is not null,
                (await rankingDetails) is { BirthDate: not null, Gender: not null });
        var listed = await list;
        return new RiderOverviewView(
            await live, await totals, await latest,
            listed?.Sessions.Skip(1).Take(RiderOverviewSections.RecentSessions).ToList(),
            await bests, await owned, await coaches, await coached, setup, homeId,
            failed.Distinct().Order(StringComparer.Ordinal).ToList())
        {
            Challenges = await takingPart, Trophies = await trophies
        };
    }

    /// <summary>Runs one card with its own timeout; a failure is logged, named in <paramref name="failed"/> and yields null.</summary>
    private async Task<T?> Card<T>(string section, Func<CancellationToken, Task<T>> load, System.Collections.Concurrent.ConcurrentBag<string> failed,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CardTimeout);
        try
        {
            return await load(timeout.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is not OutOfMemoryException)
        {
            logger.LogWarning(exception, "The My riding overview card {Section} could not load", section);
            failed.Add(section);
            return default;
        }
    }

    private async Task<string> ZoneAsync(Task<Guid?> home, string fallback, CancellationToken cancellationToken)
    {
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(fallback, out _) ? fallback : "UTC";
        if (await home is not { } facility) return zone;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CardTimeout);
            var found = (await facilities.GetVisibleFacilitiesAsync(timeout.Token)).FirstOrDefault(f => f.Id == facility)?.TimeZone;
            return found is { Length: > 0 } && TimeZoneInfo.TryFindSystemTimeZoneById(found, out _) ? found : zone;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is not OutOfMemoryException)
        {
            logger.LogWarning(exception, "The home facility's time zone could not load; the overview uses {TimeZone}", zone);
            return zone;
        }
    }

    private async Task<RiderOverviewTotals?> TotalsAsync(Guid? riderId, string zone, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Two week buckets reach back to last Monday; eight days back always lands in last week or the one before.
        var weeks = sessions.GetActivityAsync(riderId, now.AddDays(-8), now, Contracts.RiderActivityBuckets.Week, zone, cancellationToken);
        var month = sessions.GetActivityAsync(riderId, now.AddSeconds(-1), now, Contracts.RiderActivityBuckets.Month, zone, cancellationToken);
        var weekBuckets = (await weeks).Buckets;
        var monthBuckets = (await month).Buckets;
        if (weekBuckets.Count < 2 || monthBuckets.Count < 1) return null;
        return new RiderOverviewTotals(zone, weekBuckets[^1], weekBuckets[^2], monthBuckets[^1]);
    }

    private async Task<RiderOverviewLive?> LiveAsync(Guid? riderId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        RiderLiveSessionDTO live;
        try
        {
            // Only recent samples: the card needs the last lap, not the whole session.
            var since = now.AddMinutes(-5);
            live = riderId is { } rider
                ? await statistics.GetRiderLiveSessionAsync(rider, since, cancellationToken)
                : await statistics.GetOwnLiveSessionAsync(since, cancellationToken);
        }
        catch (ApiException exception) when (exception.StatusCode is 204 or 304 or 402)
        {
            return null; // not riding, or riding where live timing is not shown
        }
        var lap = live.Samples.Where(s => s.CoursePointStartId == s.CoursePointEndId).MaxBy(s => s.TimeEnd);
        return new RiderOverviewLive(live.Session.Id, live.Session.FacilityId, live.Session.TimeStart, live.Session.TimeEnd,
            live.Session.DistanceMetres, RiderSessionService.Duration(live.Session.MovingTime),
            lap is null ? null : RiderSessionService.Duration(lap.Duration));
    }

    private async Task<IReadOnlyList<RiderOverviewTransponder>?> TranspondersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var page = await transponders.GetTranspondersAsync(false, 0, 10, "", includeHistory: false, cancellationToken: cancellationToken);
        var current = page.Items
            .Where(row => row.Ownership is null || (row.Ownership.OwnedFrom <= now && (row.Ownership.OwnedTo is null || row.Ownership.OwnedTo > now)))
            .GroupBy(row => row.Transponder.Id).Select(group => group.First().Transponder).ToList();
        var statuses = await Task.WhenAll(current.Select(async transponder =>
        {
            if (!transponder.CanViewStatus) return null;
            try { return (await transponderStatus.GetAsync(transponder.Id, 0, 0, 1, cancellationToken)).Status; }
            catch (HttpRequestException) { return null; }
        }));
        return current.Select((transponder, index) => new RiderOverviewTransponder(transponder.Id, transponder.Label, transponder.Type,
            transponder.LastSeen, statuses[index]?.LowBattery == true, statuses[index]?.LowStrength == true, statuses[index]?.LowHits == true)).ToList();
    }

    private async Task<RiderOverviewCoaches?> CoachesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var grants = access.MyCoachesAsync(cancellationToken);
        var invites = access.MyCoachInvitesAsync(cancellationToken);
        var active = (await grants).Where(g => g.RevokedAt is null && (g.ExpiresAt is null || g.ExpiresAt > now))
            .OrderByDescending(g => g.GrantedAt).Select(g => new RiderOverviewCoach(g.Id, g.SubjectName, g.ExpiresAt)).ToList();
        var pending = (await invites).Count(i => i.AcceptedAt is null && i.RevokedAt is null && i.ExpiresAt > now);
        return new RiderOverviewCoaches(active, pending);
    }

    public async Task<IReadOnlyList<RiderOverviewCoachedRider>> GetCoachedRidersAsync(string timeZone, CancellationToken cancellationToken = default)
    {
        var zone = await ZoneAsync(homeFacility.GetAsync(cancellationToken), timeZone, cancellationToken);
        return await CoachedAsync(time.GetUtcNow(), RiderOverviewSections.MaxCoachingRiders, zone, cancellationToken);
    }

    /// <param name="zone">When set, also reads each rider's distance this week in that zone (the coaching page).</param>
    private async Task<IReadOnlyList<RiderOverviewCoachedRider>> CoachedAsync(DateTimeOffset now, int limit, string? zone, CancellationToken cancellationToken)
    {
        var ids = CoachedRiders.Ids(http.HttpContext?.User).Take(limit).ToList();
        var riders = await Task.WhenAll(ids.Select(async id =>
        {
            var profile = sessions.GetRiderProfileAsync(id, cancellationToken);
            var latest = sessions.ListAsync(id, null, null, null, 0, 1, cancellationToken);
            var week = zone is null ? null : sessions.GetActivityAsync(id, now.AddSeconds(-1), now, Contracts.RiderActivityBuckets.Week, zone, cancellationToken);
            string? name = null;
            double? distance = null;
            Contracts.RiderSessionSummaryDTO? last = null;
            try { name = (await profile)?.ProfileName; } catch (HttpRequestException) { }
            try { last = (await latest).Sessions.FirstOrDefault(); } catch (HttpRequestException) { }
            if (week is not null)
                try { distance = (await week).Buckets.LastOrDefault()?.DistanceMetres ?? 0; } catch (HttpRequestException) { }
            return new RiderOverviewCoachedRider(id, name, last?.TimeEnd,
                last is not null && now - last.TimeEnd <= RiderOverviewSections.OnTrackWindow, distance);
        }));
        return riders.OrderByDescending(r => r.OnTrack).ThenByDescending(r => r.LastRide)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
