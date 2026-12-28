using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The editor's copy of a period left out of leaderboards. Dates and times are entered in the facility's time zone,
/// whatever zone the admin's own times show in: a race starts at the track's clock.
/// </summary>
public sealed class LeaderboardExclusionDraft
{
    public LeaderboardExclusionKind Kind { get; set; } = LeaderboardExclusionKind.Race;
    public string Reason { get; set; } = "";
    public ZonedInstantDraft Start { get; private init; } = new();
    public ZonedInstantDraft End { get; private init; } = new();

    /// <summary>A new period on the facility's current day; the admin fills in the times.</summary>
    public static LeaderboardExclusionDraft New(DateTimeOffset now, EffectiveDisplaySettings facility)
    {
        var today = facility.Local(now).Date;
        return new() { Start = new() { Date = today, Time = null }, End = new() { Date = today, Time = null } };
    }

    public static LeaderboardExclusionDraft From(LeaderboardExclusionDTO exclusion, EffectiveDisplaySettings facility) => new()
    {
        Kind = exclusion.Kind,
        Reason = exclusion.Reason,
        Start = ZonedInstantDraft.FromInstant(exclusion.StartsAtUtc, facility),
        End = ZonedInstantDraft.FromInstant(exclusion.EndsAtUtc, facility)
    };

    /// <summary>A period ends on or after the day it starts, so moving the start past the end takes the end along.</summary>
    public void StartChanged()
    {
        if (Start.Date is not { } start || (End.Date is { } end && end >= start)) return;
        End.Date = start;
        End.Changed();
    }

    /// <summary>The period to save, or null with a resource key per field when something is missing or wrong.</summary>
    public SaveLeaderboardExclusionDTO? Build(EffectiveDisplaySettings facility, out Dictionary<string, string> errors)
    {
        errors = [];
        var starts = Resolve(Start, "startsAtUtc", facility, errors);
        var ends = Resolve(End, "endsAtUtc", facility, errors);
        foreach (var (field, codes) in LeaderboardExclusionRules.Validate(Kind, Reason, starts, ends))
            errors.TryAdd(field, codes[0] switch
            {
                LeaderboardExclusionRules.Required => "RequiredError",
                LeaderboardExclusionRules.EndBeforeStart => "LeaderboardExclusionEndBeforeStart",
                LeaderboardExclusionRules.TooLongPeriod => "LeaderboardExclusionTooLongPeriod",
                _ => "LeaderboardExclusionInvalid"
            });
        return errors.Count == 0 ? new(Kind, Reason.Trim(), starts, ends) : null;
    }

    private static DateTimeOffset Resolve(ZonedInstantDraft draft, string field, EffectiveDisplaySettings facility, Dictionary<string, string> errors)
    {
        try { return draft.Resolve(facility); }
        catch (PresentationValidationException exception) { errors[field] = exception.ResourceKey; return default; }
    }
}
