using System.Globalization;
using System.Text;
using VeloTime.Module.Challenges.Interface;
using VeloTime.Module.Facilities.Interface;

namespace VeloTime.Module.Challenges.Service;

/// <summary>Validation and the scoring rules of docs/challenges-plan.md. Pure functions.</summary>
public static class ChallengeRules
{
    /// <summary>The draft trimmed and ordered, or null with <paramref name="errors"/>.</summary>
    public static ChallengeDraftDTO? Normalize(ChallengeDraftDTO draft, out Dictionary<string, string[]> errors)
    {
        var found = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var english = Text(draft.English, "english");
        var norwegian = Text(draft.Norwegian, "norwegian");
        if (!SportIsKnown(draft)) found["sport"] = [ChallengeFieldCodes.Invalid];
        if (!Enum.IsDefined(draft.Metric)) found["metric"] = [ChallengeFieldCodes.Invalid];
        if (!Enum.IsDefined(draft.Enrolment)) found["enrolment"] = [ChallengeFieldCodes.Invalid];

        var facilities = draft.AllFacilities ? [] : (draft.FacilityIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        if (!draft.AllFacilities && facilities.Count == 0) found["facilityIds"] = [ChallengeFieldCodes.Required];
        if (facilities.Count > ChallengeLimits.MaximumFacilities) found["facilityIds"] = [ChallengeFieldCodes.TooMany];

        var item = draft.Metric == ChallengeMetric.BestTime ? draft.StatisticsItemId : null;
        if (draft.Metric == ChallengeMetric.BestTime && item is null) found["statisticsItemId"] = [ChallengeFieldCodes.Required];

        var (from, to) = (WholeSeconds(draft.From), WholeSeconds(draft.To));
        if (from.Year is < 2000 or > 2200) found["from"] = [ChallengeFieldCodes.Invalid];
        if (to <= from) found["to"] = [ChallengeFieldCodes.EndsBeforeStart];
        else if (to - from > TimeSpan.FromDays(ChallengeLimits.MaximumDays)) found["to"] = [ChallengeFieldCodes.TooLong];
        if (!FacilityTimeZone.IsValid(draft.TimeZone)) found["timeZone"] = [ChallengeFieldCodes.Invalid];

        var goals = Goals(draft.Goals, "goals");
        var teams = Teams();
        if (draft.SettlingHours is < 0 or > ChallengeLimits.MaximumSettlingHours) found["settlingHours"] = [ChallengeFieldCodes.Invalid];

        errors = found;
        return found.Count > 0 ? null : draft with
        {
            English = english, Norwegian = norwegian, FacilityIds = facilities, StatisticsItemId = item, From = from, To = to, Goals = goals,
            Teams = teams
        };

        List<double> Goals(IReadOnlyList<double>? wanted, string field)
        {
            var goals = (wanted ?? []).Select(goal => draft.Metric == ChallengeMetric.Distance ? Math.Round(goal, 3) : goal).Distinct().ToList();
            goals = (LowerIsBetter(draft.Metric) ? goals.OrderDescending() : goals.Order()).ToList();
            if (goals.Count > ChallengeLimits.MaximumGoals) found[field] = [ChallengeFieldCodes.TooMany];
            else if (goals.Any(goal => !double.IsFinite(goal) || goal <= 0 || goal > 1e9 || !WholeUnits(draft.Metric, goal)))
                found[field] = [ChallengeFieldCodes.Invalid];
            return goals;
        }

        ChallengeTeamRulesDTO? Teams()
        {
            if (draft.Teams is not { } rules) return null;
            rules = rules with { Goals = Goals(rules.Goals, "teams.goals") };
            if (draft.Enrolment == ChallengeEnrolment.Everyone) found["enrolment"] = [ChallengeFieldCodes.NeedsJoining];
            if (!Enum.IsDefined(rules.Rule) || rules.Rule == ChallengeTeamRule.Total && draft.Metric == ChallengeMetric.BestTime)
                found["teams.rule"] = [ChallengeFieldCodes.Invalid];
            if (rules.MaximumMembers is < ChallengeLimits.MinimumTeamSize or > ChallengeLimits.MaximumTeamSize)
                found["teams.maximumMembers"] = [ChallengeFieldCodes.Invalid];
            if (rules.Rule != ChallengeTeamRule.BestMembers) return rules with { BestMembers = null };
            if (rules.BestMembers is not { } best) found["teams.bestMembers"] = [ChallengeFieldCodes.Required];
            else if (best < 1 || best > rules.MaximumMembers) found["teams.bestMembers"] = [ChallengeFieldCodes.Invalid];
            return rules;
        }

        ChallengeTextDTO Text(ChallengeTextDTO? text, string field)
        {
            var name = text?.Name?.Trim() ?? "";
            var description = string.IsNullOrWhiteSpace(text?.Description) ? null : text.Description.Trim();
            if (name.Length == 0) found[$"{field}.name"] = [ChallengeFieldCodes.Required];
            else if (name.Length > ChallengeLimits.MaximumNameLength) found[$"{field}.name"] = [ChallengeFieldCodes.TooLong];
            if (description?.Length > ChallengeLimits.MaximumDescriptionLength) found[$"{field}.description"] = [ChallengeFieldCodes.TooLong];
            return new(name, description);
        }
    }

    public static bool LowerIsBetter(ChallengeMetric metric) => metric == ChallengeMetric.BestTime;

    /// <summary>The highest goal reached, from 1; 0 for none.</summary>
    public static int GoalLevel(ChallengeMetric metric, double score, IEnumerable<(int Level, double Target)> goals) =>
        goals.Where(goal => LowerIsBetter(metric) ? score <= goal.Target : score >= goal.Target)
            .Select(goal => goal.Level).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The score with distances in whole millimetres. Statistics adds laps up in floating point, so 8 laps of 199.8 m can come
    /// back a hair under 1598.4 m, which would miss a goal or break a tie for good.
    /// </summary>
    public static RiderScore Exact(ChallengeMetric metric, RiderScore rider) => rider with
    {
        Score = metric == ChallengeMetric.Distance ? Math.Round(rider.Score, 3) : rider.Score,
        DistanceMetres = rider.DistanceMetres is { } metres ? Math.Round(metres, 3) : null
    };

    /// <summary>Competition ranks (1, 1, 3) of the public riders; private riders get none.</summary>
    public static IReadOnlyDictionary<Guid, int> Ranks(ChallengeMetric metric, IEnumerable<RiderScore> riders) =>
        Ranks(metric, riders.Where(rider => rider.IsPublic).Select(rider => (rider.UserId, rider.Score)));

    /// <summary>Competition ranks (1, 1, 3) of riders or teams.</summary>
    public static IReadOnlyDictionary<Guid, int> Ranks(ChallengeMetric metric, IEnumerable<(Guid Id, double Score)> scores)
    {
        var ordered = BestFirst(metric, scores);
        var ranks = new Dictionary<Guid, int>();
        for (var index = 0; index < ordered.Count; index++)
            ranks[ordered[index].Id] = index > 0 && ordered[index].Score.Equals(ordered[index - 1].Score)
                ? ranks[ordered[index - 1].Id] : index + 1;
        return ranks;
    }

    /// <summary>
    /// A team's score and the members it comes from, or null while it has none. With the best members counting, one who ties
    /// with the last of them counts too, so that chance does not decide who gets the trophy; the score is the same.
    /// </summary>
    public static (double Score, IReadOnlySet<Guid> Counted)? TeamScore(ChallengeMetric metric, ChallengeTeamRule rule, int? bestMembers,
        IEnumerable<(Guid Id, double Score)> members)
    {
        var ordered = BestFirst(metric, members.Where(member => member.Score > 0));
        if (ordered.Count == 0) return null;
        var count = rule == ChallengeTeamRule.BestMembers ? bestMembers ?? 1 : ordered.Count;
        if (LowerIsBetter(metric) && ordered.Count < count) return null;
        var best = ordered.Take(count).ToList();
        var sum = best.Sum(member => member.Score);
        // Rounded, so that the order the members are added in cannot break a tie.
        var score = LowerIsBetter(metric) ? Math.Round(sum / best.Count, 6) : Math.Round(sum, 3);
        return (score, ordered.Where(member => best.Contains(member) || member.Score.Equals(best[^1].Score)).Select(member => member.Id).ToHashSet());
    }

    private static List<(Guid Id, double Score)> BestFirst(ChallengeMetric metric, IEnumerable<(Guid Id, double Score)> scores) =>
        (LowerIsBetter(metric) ? scores.OrderBy(s => s.Score) : scores.OrderByDescending(s => s.Score)).ToList();

    /// <summary>A team name in one line, or null with the reason: names show on public screens.</summary>
    public static string? TeamName(string? text, out string? error)
    {
        var name = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        error = name.Length == 0 ? ChallengeFieldCodes.Required
            : name.Length > ChallengeLimits.MaximumTeamNameLength ? ChallengeFieldCodes.TooLong
            : !name.Any(char.IsLetterOrDigit) || name.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format)
                // A few characters stand for whole phrases, so a short name can have a long key.
                || TeamNameKey(name).Length > MaximumTeamNameKeyLength ? ChallengeFieldCodes.Invalid : null;
        return error is null ? name : null;
    }

    public const int MaximumTeamNameKeyLength = 200;

    /// <summary>The name as names are compared: without regard to case or how its letters are encoded.</summary>
    public static string TeamNameKey(string name) => name.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    /// <summary>The built-in artwork of a trophy: the metric with gold, silver, bronze or the goal level.</summary>
    public static string Artwork(ChallengeMetric metric, ChallengeTrophyKind kind, int level)
    {
        var picture = metric switch
        {
            ChallengeMetric.Laps => "laps",
            ChallengeMetric.Distance => "distance",
            ChallengeMetric.ActiveDays => "days",
            _ => "time"
        };
        return IsGoal(kind) ? $"{picture}-goal-{level}" : $"{picture}-{level switch { 1 => "gold", 2 => "silver", _ => "bronze" }}";
    }

    /// <summary>For a goal, a rider's or a team's, rather than a place.</summary>
    public static bool IsGoal(ChallengeTrophyKind kind) => kind is ChallengeTrophyKind.Goal or ChallengeTrophyKind.TeamGoal;

    /// <summary>What must not change once the challenge has started: everything but the texts and the settling time.</summary>
    public static bool SameRules(ChallengeDraftDTO a, ChallengeDraftDTO b) =>
        (a.Sport, a.AllFacilities, a.Metric, a.StatisticsItemId, a.From.UtcDateTime, a.To.UtcDateTime, a.TimeZone, a.Enrolment, a.PlacementTrophies, Rules(a)) ==
        (b.Sport, b.AllFacilities, b.Metric, b.StatisticsItemId, b.From.UtcDateTime, b.To.UtcDateTime, b.TimeZone, b.Enrolment, b.PlacementTrophies, Rules(b)) &&
        a.FacilityIds.Order().SequenceEqual(b.FacilityIds.Order()) && a.Goals.SequenceEqual(b.Goals) &&
        (a.Teams?.Goals ?? []).SequenceEqual(b.Teams?.Goals ?? []);

    /// <summary>Without the goals, which records compare by reference.</summary>
    private static ChallengeTeamRulesDTO? Rules(ChallengeDraftDTO draft) => draft.Teams is { } rules ? rules with { Goals = null } : null;

    private static bool SportIsKnown(ChallengeDraftDTO draft) => Facilities.Interface.Sports.SportProfiles.IsKnown(draft.Sport);

    private static bool WholeUnits(ChallengeMetric metric, double goal) =>
        metric is not (ChallengeMetric.Laps or ChallengeMetric.ActiveDays) || goal == Math.Floor(goal);

    private static DateTimeOffset WholeSeconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));
    }
}
