namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>The highest average power a rider's device recorded over one duration in a session
/// (api/device-recording-contract.md "Power bests").</summary>
/// <param name="Duration">How long it was held: 1 (peak), 5, 15 or 30 seconds, 1, 5 or 20 minutes.</param>
/// <param name="Power">Average power in watts, coasting included.</param>
/// <param name="Start">When it began, on the device's clock.</param>
public sealed record DevicePowerBestDTO(TimeSpan Duration, double Power, DateTimeOffset Start);

/// <summary>A rider's best average power per duration over their sessions with recorded power, and each session's own.</summary>
/// <param name="Bests">The best per duration, shortest first; durations never recorded are left out.</param>
/// <param name="Sessions">The sessions with power, newest first.</param>
/// <param name="Truncated">There are older sessions with power that were not read.</param>
public sealed record RiderPowerBestsDTO(
    IReadOnlyList<RiderPowerBestDTO> Bests,
    IReadOnlyList<RiderSessionPowerDTO> Sessions,
    bool Truncated);

/// <summary>A rider's best average power for one duration: when, in which session and where.</summary>
public sealed record RiderPowerBestDTO(TimeSpan Duration, double Power, DateTimeOffset Start, Guid SessionId, Guid FacilityId);

/// <summary>The power bests of one session, shortest duration first.</summary>
public sealed record RiderSessionPowerDTO(Guid SessionId, Guid FacilityId, DateTimeOffset TimeStart, IReadOnlyList<DevicePowerBestDTO> Bests);
