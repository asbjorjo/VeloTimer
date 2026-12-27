namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>Why times ridden in a period do not count on leaderboards (api/statistics-leaderboard-exclusions-contract.md).</summary>
public enum LeaderboardExclusionKind
{
    /// <summary>Not excluded. Never valid for a period; results that count carry null instead.</summary>
    None = 0,
    /// <summary>A race, where riders draft in a bunch (mass starts).</summary>
    Race = 1,
    /// <summary>A derny session whose derny the loops did not read. Track cycling times in it are also derny-paced.</summary>
    Derny = 2,
    /// <summary>Anything else; the reason says what.</summary>
    Other = 3
}

/// <summary>
/// A period at a facility whose times are left out of leaderboards and records. A result is left out when any part of it
/// falls inside [StartsAtUtc, EndsAtUtc). Riders with a session in the period see the kind and the reason.
/// </summary>
/// <param name="Id">The period.</param>
/// <param name="FacilityId">The facility it applies to.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Reason">Shown to riders, for example the name of the race.</param>
/// <param name="StartsAtUtc">Start, inclusive.</param>
/// <param name="EndsAtUtc">End, exclusive.</param>
/// <param name="CreatedAtUtc">When the period was added.</param>
/// <param name="UpdatedAtUtc">When it was last changed; equal to CreatedAtUtc when never changed.</param>
public sealed record LeaderboardExclusionDTO(Guid Id, Guid FacilityId, LeaderboardExclusionKind Kind, string Reason,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc);

/// <summary>A facility's excluded periods, latest first.</summary>
public sealed record LeaderboardExclusionsDTO(Guid FacilityId, IReadOnlyList<LeaderboardExclusionDTO> Exclusions);

/// <summary>Adds or replaces an excluded period; see <see cref="LeaderboardExclusionDTO"/> and <see cref="LeaderboardExclusionRules"/>.</summary>
public sealed record SaveLeaderboardExclusionDTO(LeaderboardExclusionKind Kind, string Reason,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc);

/// <summary>An excluded period that overlaps a rider's session: what the rider is told.</summary>
public sealed record SessionLeaderboardExclusionDTO(LeaderboardExclusionKind Kind, string Reason,
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc);

/// <summary>Limits of an excluded period, shared by the API and the editor.</summary>
public static class LeaderboardExclusionRules
{
    public const int MaximumPerFacility = 1000;
    public const int MaximumReasonLength = 200;
    /// <summary>A longer closure is several periods; one change then never recomputes more than this.</summary>
    public static readonly TimeSpan MaximumLength = TimeSpan.FromDays(31);

    /// <summary>A start outside these years is a typing mistake.</summary>
    public const int EarliestYear = 2000, LatestYear = 2100;

    public const string Required = "required";
    public const string TooLong = "tooLong";
    public const string Invalid = "invalid";
    public const string EndBeforeStart = "endBeforeStart";
    public const string TooLongPeriod = "tooLongPeriod";

    /// <summary>Error codes per field (camelCase); empty when the period is valid.</summary>
    public static Dictionary<string, string[]> Validate(LeaderboardExclusionKind kind, string? reason, DateTimeOffset startsAt,
        DateTimeOffset endsAt)
    {
        var errors = new Dictionary<string, string[]>();
        if (kind is not (LeaderboardExclusionKind.Race or LeaderboardExclusionKind.Derny or LeaderboardExclusionKind.Other))
            errors["kind"] = [Invalid];
        if (string.IsNullOrWhiteSpace(reason)) errors["reason"] = [Required];
        else if (reason.Trim().Length > MaximumReasonLength) errors["reason"] = [TooLong];
        if (startsAt == default) errors["startsAtUtc"] = [Required];
        else if (startsAt.UtcDateTime.Year is < EarliestYear or > LatestYear) errors["startsAtUtc"] = [Invalid];
        if (endsAt == default) errors["endsAtUtc"] = [Required];
        else if (endsAt <= startsAt) errors["endsAtUtc"] = [EndBeforeStart];
        else if (startsAt != default && endsAt - startsAt > MaximumLength) errors["endsAtUtc"] = [TooLongPeriod];
        return errors;
    }
}
