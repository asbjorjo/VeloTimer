namespace VeloTime.Module.Timing.Interface.Data;

/// <summary>
/// A transponder read at a facility's timing points in a window ("Transponders seen here",
/// api/timing-loop-health-contract.md). A passing counts for the facility its installation was assigned to at the
/// passing's time. Strength is in the decoder's own units; strength and hits are null when the agent does not send them.
/// <paramref name="OwnerUserId"/> is the owner at <paramref name="LastSeenUtc"/>, for the WebUI BFF to turn into a
/// public profile name or "Private rider"; it must not be shown to timing viewers as is.
/// </summary>
public sealed record TransponderSeenDTO(
    Guid TransponderId,
    string TransponderType,
    string SystemId,
    string DisplayCode,
    string Label,
    DateTimeOffset LastSeenUtc,
    int Passings,
    int LowStrengthPassings,
    int LowHitsPassings,
    double? LastStrength,
    double? AverageStrength,
    int? LastHits,
    double? AverageHits,
    Guid? OwnerUserId);
