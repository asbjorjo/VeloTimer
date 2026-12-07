using VeloTime.Module.Facilities.Interface.Sports;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The sport a visit opens on (docs/multi-sport-plan.md "Default sport per host"): the visitor's own pick, remembered
/// per device in <see cref="Cookie"/>, else the host's sport from the gateway's <see cref="Header"/>, else
/// <c>WebUI:DefaultSport</c>. Presentation only: it picks what public pages show first and grants nothing. Pages about
/// one facility follow that facility's sport instead.
/// </summary>
/// <param name="Sport">The sport public pages show.</param>
/// <param name="HostSport">The sport of the host the visitor came in on.</param>
public sealed record SiteSport(SportType Sport, SportType HostSport)
{
    public const string Header = "X-VeloTime-Sport";
    public const string Cookie = "velotime-sport";
    public const string DefaultSportSetting = "WebUI:DefaultSport";

    public static SiteSport Default { get; } = new(SportProfiles.DefaultSport, SportProfiles.DefaultSport);

    /// <summary>The sports the switcher offers: the ones VeloTime runs today.</summary>
    public static IReadOnlyList<SportType> Offered { get; } = [SportType.TrackCycling, SportType.LongTrackSkating];

    /// <summary>The sport's name for API filters.</summary>
    public string Name => Sport.ToString();

    public bool Skating => IsSkating(Sport);

    public static bool IsSkating(SportType sport) =>
        sport is SportType.LongTrackSkating or SportType.ShortTrackSkating or SportType.InlineSkating;

    /// <summary>Strings with a skating wording, kept as <c>{key}_Skating</c> in SharedResource.</summary>
    public static IReadOnlySet<string> SkatingKeys { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "AreaMyRiding", "TodayNoResultsHelp", "MySessionsEmpty", "PersonalLapCount", "RidersICoachTitle", "RidersICoachHelp",
        "RidersICoachEmpty", "AboutVeloTimeSubtitle", "LiveSquadRiders", "LiveSquadDescription", "PersonalBestsDescription"
    };

    /// <summary>The resource key in the site sport's words: the skating variant where one exists.</summary>
    public string Key(string key) => Skating && SkatingKeys.Contains(key) ? key + "_Skating" : key;

    /// <summary>A known sport name, case-sensitive, else null; anything a client sends is checked this way.</summary>
    public static SportType? Parse(string? value) =>
        !string.IsNullOrEmpty(value) && char.IsUpper(value[0]) && Enum.TryParse<SportType>(value, ignoreCase: false, out var sport)
        && SportProfiles.IsKnown(sport) ? sport : null;

    /// <summary>The visit's sport from the cookie, the gateway header and the configured default, in that order.</summary>
    public static SiteSport Resolve(string? cookie, string? header, string? configured)
    {
        var host = Parse(header) ?? Parse(configured) ?? SportProfiles.DefaultSport;
        return new(Parse(cookie) ?? host, host);
    }
}
