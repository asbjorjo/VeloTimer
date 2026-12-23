using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Conditions;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Race pace from the Statistics API with the signed-in user's token (api/race-pace-contract.md): <c>/me</c> for the
/// rider, <c>/riders/{riderId}</c> for a coach.</summary>
public sealed class RacePaceService(IStatisticsClient statistics) : IRacePaceService
{
    public Task<Contracts.RacePaceDTO> GetAsync(Guid? riderId, RacePaceRequest request, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var air = request.Air ?? new RiderConditionsReference();
            var conditions = air.Current ? "Current" : null;
            var p = riderId is { } rider
                ? await statistics.GetRiderRacePaceAsync(rider, request.StatisticsItemId, request.Start!, request.TrackId, request.LapMetres,
                    request.Target, request.Include!, request.Exclude!, air.FacilityId, conditions!, air.AirDensity, air.Elevation, air.Pressure,
                    air.SeaLevelPressure, air.Temperature, air.RelativeHumidity, cancellationToken)
                : await statistics.GetOwnRacePaceAsync(request.StatisticsItemId, request.Start!, request.TrackId, request.LapMetres,
                    request.Target, request.Include!, request.Exclude!, air.FacilityId, conditions!, air.AirDensity, air.Elevation, air.Pressure,
                    air.SeaLevelPressure, air.Temperature, air.RelativeHumidity, cancellationToken);
            return new Contracts.RacePaceDTO(p.StatisticsItemId, p.DistanceMetres, p.Start, p.LapMetres, p.TrackId, p.NoneReason,
                p.OtherStartEfforts,
                p.Reference is { } d
                    ? new Contracts.RiderConditionsReferenceDTO(d.Kind, d.Conditions, d.FacilityId, d.AirDensity, d.Time, d.AverageFallback,
                        d.Elevation, d.Pressure, d.Temperature, d.RelativeHumidity)
                    : null,
                Time(p.Expected), Time(p.RangeFrom), Time(p.RangeTo), p.AirEffectSeconds, Time(p.Target), p.TargetOutsideRange,
                p.Splits.Select(s => new Contracts.RacePaceSplitDTO(s.DistanceMetres, RiderSessionService.Duration(s.Time),
                    RiderSessionService.Duration(s.Lap))).ToList(),
                p.Efforts.Select(e => new Contracts.RacePaceEffortDTO(e.EntryId, e.SessionId, e.FacilityId, e.TimeEnd,
                    RiderSessionService.Duration(e.Duration), e.AirDensity, Time(e.MovedDuration), e.Start, e.Race, e.Used, e.Reason)).ToList());

            static TimeSpan? Time(string? value) => value is null ? null : RiderSessionService.Duration(value);
        });

    public Task<Contracts.RaceEffortsDTO> GetRaceEffortsAsync(Guid? riderId, Guid statisticsItemId, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var list = riderId is { } rider
                ? await statistics.ListRiderRaceEffortsAsync(rider, statisticsItemId, cancellationToken)
                : await statistics.ListOwnRaceEffortsAsync(statisticsItemId, cancellationToken);
            return new Contracts.RaceEffortsDTO(list.Efforts.Select(e => new Contracts.RaceEffortDTO(e.EntryId, e.SessionId, e.FacilityId,
                e.TimeEnd, RiderSessionService.Duration(e.Duration), e.Race)).ToList());
        });

    public Task SetRaceEffortAsync(Guid? riderId, Guid statisticsItemId, Guid entryId, bool raced, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            await AdministrationClientCall.ExecuteNoContent(() => (riderId, raced) switch
            {
                ({ } rider, true) => statistics.MarkRiderRaceEffortAsync(rider, statisticsItemId, entryId, cancellationToken),
                ({ } rider, false) => statistics.UnmarkRiderRaceEffortAsync(rider, statisticsItemId, entryId, cancellationToken),
                (null, true) => statistics.MarkOwnRaceEffortAsync(statisticsItemId, entryId, cancellationToken),
                (null, false) => statistics.UnmarkOwnRaceEffortAsync(statisticsItemId, entryId, cancellationToken),
            });
            return true;
        });
}
