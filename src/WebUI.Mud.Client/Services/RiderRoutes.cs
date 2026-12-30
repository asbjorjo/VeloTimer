namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Page routes of the signed-in rider's own area (docs/rider-overview-plan.md "New routes"). Base-relative, without a
/// leading slash, like the other route helpers.
/// </summary>
public static class RiderRoutes
{
    public const string Overview = "me";
    public const string Sessions = "me/sessions";
    public const string PersonalBests = "me/personal-bests";
    public const string Conditions = "me/conditions";
    public const string RacePace = "me/race-pace";
    public const string Live = "me/live";
    public const string Transponders = "me/transponders";
    public const string Account = "me/account";

    public const string Trophies = "me/trophies";
    /// <summary>Riding teams (docs/team-pursuit-plan.md); the teams of a challenge live on the challenge.</summary>
    public const string Teams = "me/teams";
    /// <summary>Open to every signed-in user, next to the results.</summary>
    public const string Challenges = "challenges";

    public const string Coaching = "coach";
    public const string CoachLive = "coach/live";

    /// <summary>A coached rider's overview, or the signed-in rider's own when <paramref name="riderId"/> is null.</summary>
    public static string OverviewPage(Guid? riderId) => riderId is { } rider ? CoachRider(rider) : Overview;

    public static string CoachRider(Guid riderId) => $"{Coaching}/riders/{riderId:D}";

    public static string TrophiesPage(Guid? riderId) => riderId is { } rider ? $"{CoachRider(rider)}/trophies" : Trophies;

    public static string Challenge(Guid id) => $"{Challenges}/{id:D}";
    /// <summary>The link a captain shares to invite someone to the team.</summary>
    public static string TeamInvite(Guid challengeId, string token) => $"{Challenge(challengeId)}/join/{Uri.EscapeDataString(token)}";

    public static string Team(Guid id) => $"{Teams}/{id:D}";
    /// <summary>The link a riding team's manager shares to let riders or coaches in.</summary>
    public static string RidingTeamInvite(string token) => $"{Teams}/join/{Uri.EscapeDataString(token)}";

    public static string Transponder(Guid id) => $"{Transponders}/{id:D}";

    public static string AdminTransponder(Guid id) => $"admin/timing/transponders/{id:D}";

    /// <summary>An Account tab: <c>display</c> (the default), <c>privacy</c> or <c>security</c>.</summary>
    public static string AccountTab(string tab) => tab == "display" ? Account : $"{Account}?tab={tab}";
}

/// <summary>
/// The rider pages that moved under <c>/me</c>, old path to new path. The server answers the old paths with 308 so
/// bookmarks, shared links and links typed into notices keep working; the old routes redirect indefinitely
/// (docs/rider-overview-plan.md "Redirects").
/// </summary>
public static class LegacyRiderRoutes
{
    /// <summary>The old route templates the server answers with a redirect.</summary>
    public static readonly IReadOnlyList<string> Templates =
        ["/sessions", "/sessions/{id:guid}", "/personal-bests", "/live", "/live/squad", "/transponders", "/transponders/{id:guid}", "/profile"];

    /// <summary>
    /// The new location for an old path, with the query string kept, or null when the path did not move. A coach's
    /// <c>?rider=</c> on sessions, personal bests or live becomes the <c>/coach/riders/{id}/...</c> path.
    /// </summary>
    public static string? Resolve(string path, string? query = null)
    {
        var parameters = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query);
        var rider = parameters.TryGetValue(RiderSessionRoutes.RiderQuery, out var value) ? RiderSessionRoutes.ParseRider(value.ToString()) : null;
        var segments = path.Trim('/').Split('/');
        string? target = segments switch
        {
            ["sessions"] => RiderSessionRoutes.ListPage(rider),
            ["sessions", var id] when Guid.TryParse(id, out var session) => RiderSessionRoutes.DetailPage(session, rider),
            ["personal-bests"] => RiderSessionRoutes.PersonalBestsPage(rider),
            ["live"] => RiderLiveRoutes.Page(rider),
            ["live", "squad"] => RiderRoutes.CoachLive,
            ["transponders"] => RiderRoutes.Transponders,
            ["transponders", var id] when Guid.TryParse(id, out var transponder) => RiderRoutes.Transponder(transponder),
            ["profile"] => RiderRoutes.Account,
            _ => null,
        };
        if (target is null) return null;
        if (rider is not null) parameters.Remove(RiderSessionRoutes.RiderQuery);
        var rest = parameters.SelectMany(pair => pair.Value.Select(item => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(item ?? "")}"));
        var remaining = string.Join('&', rest);
        return "/" + target + (remaining.Length == 0 ? "" : "?" + remaining);
    }
}
