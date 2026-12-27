namespace VeloTime.Module.Challenges.Interface;

/// <summary>Routes of the Challenges API (api/challenges-contract.md).</summary>
public static class ChallengeRoutes
{
    public const string Administration = "/api/challenges/administration";
    public const string AdministrationItem = Administration + "/{id:guid}";

    /// <summary>For riders: every published challenge they may see.</summary>
    public const string Riders = "/api/challenges";

    /// <summary>Anonymous, inside the cluster only: a challenge as an info screen at the facility shows it.</summary>
    public const string Screen = Riders + "/screens/{facilityId:guid}/{id:guid}";

    public static string Path(Guid id) => $"{Administration}/{id}";
}

public static class ChallengeLimits
{
    public const int MaximumNameLength = 100;
    public const int MaximumDescriptionLength = 1000;
    public const int MaximumReasonLength = 500;
    public const int MaximumFacilities = 200;
    public const int MaximumGoals = 3;
    /// <summary>A year and a few days, so "this season" and "this year" always fit.</summary>
    public const int MaximumDays = 370;
    public const int DefaultSettlingHours = 48;
    public const int MaximumSettlingHours = 14 * 24;
    /// <summary>Placement trophies go to these ranks.</summary>
    public const int PodiumPlaces = 3;
    /// <summary>The most rows of a standing the admin page shows.</summary>
    public const int MaximumStandingRows = 500;
    /// <summary>The most challenges a rider's list holds, the latest first.</summary>
    public const int MaximumListed = 200;
    /// <summary>The most riders an info screen may ask for.</summary>
    public const int MaximumScreenRows = 48;
    public const int MaximumTeamNameLength = 40;
    public const int MinimumTeamSize = 2;
    public const int MaximumTeamSize = 100;
    public const int DefaultTeamSize = 6;
    /// <summary>The most teams in one challenge.</summary>
    public const int MaximumTeams = 500;
}

/// <summary>Stable <c>code</c> values of Challenges problem responses.</summary>
public static class ChallengeErrorCodes
{
    public const string Invalid = "challenges.invalid";
    public const string Forbidden = "challenges.forbidden";
    public const string NotFound = "challenges.not_found";
    /// <summary>Someone else, or the worker, changed the challenge since it was read.</summary>
    public const string VersionConflict = "challenges.version_conflict";
    /// <summary>The challenge has started, so what it measures can no longer change.</summary>
    public const string Locked = "challenges.locked";
    /// <summary>The action does not fit the challenge's state.</summary>
    public const string WrongState = "challenges.wrong_state";
    /// <summary>The challenge has started, so only an admin can change the teams.</summary>
    public const string TeamsLocked = "challenges.teams_locked";
    /// <summary>The rider has a team in this challenge already.</summary>
    public const string AlreadyInTeam = "challenges.already_in_team";
    public const string TeamFull = "challenges.team_full";
    public const string TooManyTeams = "challenges.too_many_teams";
    public const string DependencyUnavailable = "challenges.dependency_unavailable";
}

/// <summary>Validation codes in a problem's <c>errors</c>.</summary>
public static class ChallengeFieldCodes
{
    public const string Required = "required";
    public const string TooLong = "too_long";
    public const string Invalid = "invalid";
    public const string NotFound = "not_found";
    public const string OtherSport = "other_sport";
    public const string TooMany = "too_many";
    public const string EndsBeforeStart = "ends_before_start";
    /// <summary>Riders can only join a challenge that has not ended.</summary>
    public const string AlreadyEnded = "already_ended";
    /// <summary>Teams are made before the start, so a challenge with teams cannot be published after it.</summary>
    public const string AlreadyStarted = "already_started";
    /// <summary>Teams need riders who join.</summary>
    public const string NeedsJoining = "needs_joining";
    /// <summary>There are teams already, so they cannot be turned off.</summary>
    public const string InUse = "in_use";
    /// <summary>A team already has more members.</summary>
    public const string TooFew = "too_few";
    /// <summary>Another team in the challenge has the name.</summary>
    public const string Taken = "taken";
}

/// <summary>Why a standing could not be refreshed; the last good one is kept.</summary>
public static class ChallengeProblems
{
    public const string StatisticsUnavailable = "statistics_unavailable";
    public const string FacilitiesUnavailable = "facilities_unavailable";
    /// <summary>Laps without a valid distance need correcting in Statistics first.</summary>
    public const string LapsNeedCorrection = "laps_need_correction";
    /// <summary>A challenge at all facilities has none to count: no facility of the sport has an active Website subscription.</summary>
    public const string NoFacilities = "no_facilities";
}
