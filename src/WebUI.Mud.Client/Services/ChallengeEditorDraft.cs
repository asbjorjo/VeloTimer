using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Facilities.Interface.Sports;
using VeloTime.WebUI.Mud.Client.Components.Ui;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The challenge form's values. The period is entered in the challenge's own time zone; goals are entered in laps,
/// kilometres (miles for riders who show feet), days, or as a time, and sent in the API's units.
/// </summary>
public sealed class ChallengeEditorDraft
{
    private const double MetresPerMile = 1609.344;
    // Goals as they were stored, by their text: an untouched goal is sent back exactly.
    private readonly Dictionary<string, double> _stored = [];

    public string EnglishName { get; set; } = "";
    public string? EnglishDescription { get; set; }
    public string NorwegianName { get; set; } = "";
    public string? NorwegianDescription { get; set; }
    public SportType Sport { get; set; } = SportProfiles.DefaultSport;
    public bool AllFacilities { get; set; }
    public IReadOnlyCollection<Guid> FacilityIds { get; set; } = [];
    public ChallengeMetric Metric { get; private set; } = ChallengeMetric.Laps;
    public Guid? StatisticsItemId { get; set; }
    public string TimeZone { get; private set; } = "";
    public ZonedInstantDraft From { get; private set; } = new();
    public ZonedInstantDraft To { get; private set; } = new();
    public ChallengeEnrolment Enrolment { get; set; } = ChallengeEnrolment.Join;
    public string?[] Goals { get; } = new string?[ChallengeLimits.MaximumGoals];
    public bool PlacementTrophies { get; set; } = true;
    public int SettlingHours { get; set; } = ChallengeLimits.DefaultSettlingHours;
    /// <summary>Teams compete; only in a challenge riders join.</summary>
    public bool Teams { get; set; }
    public ChallengeTeamRule TeamRule { get; set; } = ChallengeTeamRule.Total;
    public int TeamBestMembers { get; set; } = 3;
    public int TeamMaximumMembers { get; set; } = ChallengeLimits.DefaultTeamSize;
    public bool RankRiders { get; set; } = true;
    public string?[] TeamGoals { get; } = new string?[ChallengeLimits.MaximumGoals];

    /// <summary>A comparable text of every field, for the unsaved-changes question.</summary>
    [JsonIgnore]
    public string Signature => FormSnapshot.Of(this);

    /// <summary>A new challenge for next month at <paramref name="facility"/>.</summary>
    public static ChallengeEditorDraft New(Guid? facility, SportType sport, string timeZone, DateTimeOffset now)
    {
        var today = TimeZoneInfo.ConvertTime(now, IanaTimeZones.Find(timeZone) ?? TimeZoneInfo.Utc);
        var first = new DateTime(today.Year, today.Month, 1).AddMonths(1);
        return new()
        {
            Sport = sport, FacilityIds = facility is { } id ? [id] : [], TimeZone = timeZone,
            From = new() { Date = first }, To = new() { Date = first.AddMonths(1) }
        };
    }

    public static ChallengeEditorDraft FromSaved(ChallengeDraftDTO challenge, EffectiveDisplaySettings display)
    {
        var settings = InZone(display, challenge.TimeZone);
        var draft = new ChallengeEditorDraft
        {
            EnglishName = challenge.English.Name, EnglishDescription = challenge.English.Description,
            NorwegianName = challenge.Norwegian.Name, NorwegianDescription = challenge.Norwegian.Description,
            Sport = challenge.Sport, AllFacilities = challenge.AllFacilities, FacilityIds = challenge.FacilityIds.ToArray(),
            Metric = challenge.Metric, StatisticsItemId = challenge.StatisticsItemId, TimeZone = challenge.TimeZone,
            From = ZonedInstantDraft.FromInstant(challenge.From, settings), To = ZonedInstantDraft.FromInstant(challenge.To, settings),
            Enrolment = challenge.Enrolment, PlacementTrophies = challenge.PlacementTrophies, SettlingHours = challenge.SettlingHours
        };
        if (challenge.Teams is { } teams)
        {
            (draft.Teams, draft.TeamRule, draft.TeamMaximumMembers, draft.RankRiders) = (true, teams.Rule, teams.MaximumMembers, teams.RankRiders);
            if (teams.BestMembers is { } best) draft.TeamBestMembers = best;
        }
        Fill(draft.Goals, challenge.Goals);
        Fill(draft.TeamGoals, challenge.Teams?.Goals ?? []);
        return draft;

        void Fill(string?[] texts, IReadOnlyList<double> goals)
        {
            for (var index = 0; index < Math.Min(goals.Count, texts.Length); index++)
            {
                var text = GoalText(challenge.Metric, goals[index], display);
                texts[index] = text;
                draft._stored[text] = goals[index];
            }
        }
    }

    /// <summary>The viewer's formats in the challenge's zone; the viewer's own zone when this host does not know it.</summary>
    public static EffectiveDisplaySettings InZone(EffectiveDisplaySettings display, string timeZone) =>
        IanaTimeZones.Find(timeZone) is { } zone ? display with { Zone = zone } : display;

    /// <summary>Goals mean something else in another metric, so they are cleared.</summary>
    public void SetMetric(ChallengeMetric metric)
    {
        if (metric == Metric) return;
        Metric = metric;
        Array.Clear(Goals);
        Array.Clear(TeamGoals);
        _stored.Clear();
        if (metric != ChallengeMetric.BestTime) StatisticsItemId = null;
        // Best times do not add up.
        else TeamRule = ChallengeTeamRule.BestMembers;
    }

    /// <summary>The period keeps its local dates and times and moves to the new zone.</summary>
    public void SetTimeZone(string timeZone)
    {
        if (timeZone == TimeZone) return;
        TimeZone = timeZone;
        From = new() { Date = From.Date, Time = From.Time };
        To = new() { Date = To.Date, Time = To.Time };
    }

    /// <summary>
    /// The request, or null with <paramref name="errors"/> for what cannot be sent: dates, the zone and goals that do
    /// not parse. The API checks everything else.
    /// </summary>
    public ChallengeDraftDTO? Build(EffectiveDisplaySettings display, out Dictionary<string, string[]> errors)
    {
        errors = [];
        if (IanaTimeZones.Find(TimeZone) is null) errors["timeZone"] = [ChallengeFieldCodes.Invalid];
        var settings = InZone(display, TimeZone);
        var from = Resolve(From, settings, "from", errors);
        var to = Resolve(To, settings, "to", errors);
        var withTeams = Teams && Enrolment == ChallengeEnrolment.Join;
        var goals = Read(Goals, "goals", display, errors);
        var teamGoals = withTeams ? Read(TeamGoals, "teams.goals", display, errors) : [];
        if (errors.Count > 0) return null;
        return new(new(EnglishName, EnglishDescription), new(NorwegianName, NorwegianDescription), Sport, AllFacilities,
            AllFacilities ? [] : FacilityIds.ToArray(), Metric, StatisticsItemId, from, to, TimeZone, Enrolment, goals, PlacementTrophies, SettlingHours,
            withTeams ? new(TeamRule, TeamRule == ChallengeTeamRule.BestMembers ? TeamBestMembers : null, TeamMaximumMembers, RankRiders, teamGoals) : null);
    }

    private List<double> Read(IEnumerable<string?> texts, string field, EffectiveDisplaySettings display, Dictionary<string, string[]> errors)
    {
        var goals = new List<double>();
        foreach (var text in texts)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (_stored.TryGetValue(text, out var stored)) goals.Add(stored);
            else if (TryGoal(Metric, text, display, out var goal)) goals.Add(goal);
            else errors[field] = [ChallengeFieldCodes.Invalid];
        }
        return goals;
    }

    private static DateTimeOffset Resolve(ZonedInstantDraft draft, EffectiveDisplaySettings settings, string field, Dictionary<string, string[]> errors)
    {
        try { return draft.Resolve(settings); }
        catch (PresentationValidationException e)
        {
            errors[field] = [e.ResourceKey == "RequiredError" ? ChallengeFieldCodes.Required : ChallengeFieldCodes.Invalid];
            return default;
        }
    }

    public static string GoalText(ChallengeMetric metric, double goal, EffectiveDisplaySettings display) => metric switch
    {
        ChallengeMetric.Distance => (goal / DistanceUnitMetres(display)).ToString("0.###", display.NumberCulture),
        ChallengeMetric.BestTime => display.Duration(TimeSpan.FromSeconds(goal)),
        _ => goal.ToString("0", display.NumberCulture)
    };

    /// <summary>Reads a goal in the metric's entry unit. Times are seconds, or minutes and hours in front with colons.</summary>
    public static bool TryGoal(ChallengeMetric metric, string text, EffectiveDisplaySettings display, out double goal)
    {
        goal = 0;
        if (metric == ChallengeMetric.BestTime)
        {
            var parts = text.Trim().Split(':');
            if (parts.Length > 3) return false;
            for (var index = 0; index < parts.Length; index++)
            {
                var last = index == parts.Length - 1;
                if (!TryNumber(parts[index], display, out var part) || (index > 0 && part >= 60) || (!last && part != Math.Floor(part))) return false;
                goal = goal * 60 + part;
            }
            goal = Math.Round(goal, 3);
            return goal > 0;
        }
        if (!TryNumber(text, display, out goal) || goal <= 0) return false;
        if (metric == ChallengeMetric.Distance) goal = Math.Round(goal * DistanceUnitMetres(display), 3);
        return metric == ChallengeMetric.Distance || goal == Math.Floor(goal);
    }

    /// <summary>
    /// A decimal comma and a decimal point both work, spaces are ignored, and the viewer's thousands separator counts as
    /// one when three digits follow: "1,000" is a thousand in English, and "12,5" is twelve and a half.
    /// </summary>
    private static bool TryNumber(string text, EffectiveDisplaySettings display, out double number)
    {
        var format = display.NumberCulture.NumberFormat;
        var plain = string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
        plain = Regex.Replace(plain, $@"{Regex.Escape(format.NumberGroupSeparator)}(?=\d{{3}}(?!\d))", "");
        plain = plain.Replace(format.NumberDecimalSeparator, ".", StringComparison.Ordinal).Replace(',', '.');
        return double.TryParse(plain, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }

    private static double DistanceUnitMetres(EffectiveDisplaySettings display) => display.DistanceUnit == "ft" ? MetresPerMile : 1000;
}
