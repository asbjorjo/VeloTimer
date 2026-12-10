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
    public const string Live = "me/live";
    public const string Transponders = "me/transponders";
    public const string Account = "me/account";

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
        ["/sessions", "/sessions/{id:guid}", "/personal-bests", "/live", "/transponders", "/transponders/{id:guid}", "/profile"];

    /// <summary>
    /// The new location for an old path, with the query string kept, or null when the path did not move.
    /// <c>/live/squad</c> stays where it is until the coaching area (phase 3).
    /// </summary>
    public static string? Resolve(string path, string? query = null)
    {
        var segments = path.Trim('/').Split('/');
        string? target = segments switch
        {
            ["sessions"] => RiderRoutes.Sessions,
            ["sessions", var id] when Guid.TryParse(id, out var session) => $"{RiderRoutes.Sessions}/{session:D}",
            ["personal-bests"] => RiderRoutes.PersonalBests,
            ["live"] => RiderRoutes.Live,
            ["transponders"] => RiderRoutes.Transponders,
            ["transponders", var id] when Guid.TryParse(id, out var transponder) => RiderRoutes.Transponder(transponder),
            ["profile"] => RiderRoutes.Account,
            _ => null,
        };
        return target is null ? null : "/" + target + (string.IsNullOrEmpty(query) || query == "?" ? "" : query.StartsWith('?') ? query : "?" + query);
    }
}
