using System.Net.Http.Json;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The My riding overview (docs/rider-overview-plan.md): one read that composes the landing page's cards. <c>riderId</c>
/// null is the signed-in rider; a rider id reads a coached rider and leaves out the rider's own cards (transponders,
/// coaches, setup). Every card loads on its own: a slow or failing module leaves its card null and names it in
/// <see cref="RiderOverviewView.Failed"/>, so one module never blanks the page.
/// </summary>
public interface IRiderOverviewService
{
    /// <param name="timeZone">The viewer's display time zone (IANA), used for weeks and months when they have no home facility.</param>
    Task<RiderOverviewView> GetAsync(Guid? riderId, string timeZone, CancellationToken cancellationToken = default);

    /// <summary>
    /// The riders the signed-in user coaches (at most <see cref="RiderOverviewSections.MaxCoachingRiders"/>), on track
    /// first, each with this week's distance (docs/rider-overview-plan.md "Coaching area").
    /// </summary>
    Task<IReadOnlyList<RiderOverviewCoachedRider>> GetCoachedRidersAsync(string timeZone, CancellationToken cancellationToken = default);
}

/// <summary>The overview's cards; null when the card failed (see <see cref="Failed"/>) or does not apply.</summary>
/// <param name="Live">The session the rider is riding now, or null when they are not on track.</param>
/// <param name="Recent">The newest listed sessions after <paramref name="Latest"/>, newest first.</param>
/// <param name="HomeFacilityId">The viewer's home facility, when set.</param>
/// <param name="Failed">The cards that could not load (<see cref="RiderOverviewSections"/>).</param>
public sealed record RiderOverviewView(
    RiderOverviewLive? Live,
    RiderOverviewTotals? Totals,
    RiderSessionDetailDTO? Latest,
    IReadOnlyList<RiderSessionSummaryDTO>? Recent,
    RiderPersonalBestsDTO? PersonalBests,
    IReadOnlyList<RiderOverviewTransponder>? Transponders,
    RiderOverviewCoaches? Coaches,
    IReadOnlyList<RiderOverviewCoachedRider>? CoachedRiders,
    RiderOverviewSetup? Setup,
    Guid? HomeFacilityId,
    IReadOnlyList<string> Failed)
{
    /// <summary>The challenges the rider takes part in that are not final, the one that ends first first.</summary>
    public IReadOnlyList<RiderChallengeDTO>? Challenges { get; init; }

    /// <summary>Latest first.</summary>
    public IReadOnlyList<RiderTrophyDTO>? Trophies { get; init; }
}

/// <summary>The live session. Distance is metres; the last lap is the latest full lap of the track (a closed-loop sample).</summary>
public sealed record RiderOverviewLive(Guid SessionId, Guid FacilityId, DateTimeOffset TimeStart, DateTimeOffset TimeEnd,
    double DistanceMetres, TimeSpan MovingTime, TimeSpan? LastLap);

/// <summary>This week, last week and this month (weeks from Monday) in <paramref name="TimeZone"/>.</summary>
public sealed record RiderOverviewTotals(string TimeZone, RiderActivityBucketDTO ThisWeek, RiderActivityBucketDTO LastWeek, RiderActivityBucketDTO ThisMonth);

/// <summary>One transponder the rider owns now, with its latest warnings.</summary>
public sealed record RiderOverviewTransponder(Guid Id, string Label, string Type, DateTimeOffset? LastSeen, bool LowBattery, bool LowStrength, bool LowHits)
{
    public bool HasWarning => LowBattery || LowStrength || LowHits;
}

/// <summary>The rider's active coaches and their open coach invites.</summary>
public sealed record RiderOverviewCoaches(IReadOnlyList<RiderOverviewCoach> Active, int PendingInvites);

public sealed record RiderOverviewCoach(Guid GrantId, string? Name, DateTimeOffset? ExpiresAt);

/// <summary>A rider the viewer coaches: name (null without a statistics profile) and their latest listed session.</summary>
/// <param name="WeekDistanceMetres">This week's distance, on the coaching page only; null when not read or unavailable.</param>
public sealed record RiderOverviewCoachedRider(Guid Id, string? Name, DateTimeOffset? LastRide, bool OnTrack, double? WeekDistanceMetres = null);

/// <summary>What the rider has not set up yet; the page shows the first missing one.</summary>
public sealed record RiderOverviewSetup(bool HasTransponder, bool HasHomeFacility, bool HasRankingDetails)
{
    public bool Complete => HasTransponder && HasHomeFacility && HasRankingDetails;
}

/// <summary>Card names in <see cref="RiderOverviewView.Failed"/>.</summary>
public static class RiderOverviewSections
{
    public const string Live = "live";
    public const string Totals = "totals";
    public const string Sessions = "sessions";
    public const string PersonalBests = "personalBests";
    public const string Transponders = "transponders";
    public const string Coaches = "coaches";
    public const string CoachedRiders = "coachedRiders";
    public const string Setup = "setup";
    public const string Challenges = "challenges";
    public const string Trophies = "trophies";

    /// <summary>Coached riders the overview lists at most.</summary>
    public const int MaxCoachedRiders = 10;

    /// <summary>Coached riders the coaching page lists at most.</summary>
    public const int MaxCoachingRiders = 50;

    /// <summary>Recent sessions after the latest.</summary>
    public const int RecentSessions = 5;

    /// <summary>A coached rider counts as on track when their latest session ended this recently.</summary>
    public static readonly TimeSpan OnTrackWindow = TimeSpan.FromMinutes(5);

    public static string CoachingUrl(string timeZone) => $"api/me/coaching?timeZone={Uri.EscapeDataString(timeZone)}";

    public static string Url(Guid? riderId, string timeZone) =>
        $"{RiderSessionRoutes.Root(riderId)}/overview?timeZone={Uri.EscapeDataString(timeZone)}";
}

public sealed class RiderOverviewHttpService(HttpClient httpClient) : IRiderOverviewService
{
    public async Task<RiderOverviewView> GetAsync(Guid? riderId, string timeZone, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderOverviewView>(RiderOverviewSections.Url(riderId, timeZone), cancellationToken)
        ?? throw new HttpRequestException("The overview response was empty.");

    public async Task<IReadOnlyList<RiderOverviewCoachedRider>> GetCoachedRidersAsync(string timeZone, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<RiderOverviewCoachedRider>>(RiderOverviewSections.CoachingUrl(timeZone), cancellationToken) ?? [];
}
