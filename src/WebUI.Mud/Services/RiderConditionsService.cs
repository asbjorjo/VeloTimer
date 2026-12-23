using System.Net;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Conditions;
using Contracts = VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// A rider's results against conditions from the Statistics API with the signed-in user's token
/// (api/rider-sessions-contract.md "Conditions"): <c>/me</c> for the rider, <c>/riders/{riderId}</c> for a coach.
/// </summary>
public sealed class RiderConditionsService(IStatisticsClient statistics) : IRiderConditionsService
{
    public async Task<Contracts.RiderSessionConditionsDTO?> GetSessionAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await AdministrationClientCall.Execute(async () =>
            {
                var c = riderId is { } rider
                    ? await statistics.GetRiderRidingSessionConditionsAsync(rider, sessionId, cancellationToken)
                    : await statistics.GetOwnRidingSessionConditionsAsync(sessionId, cancellationToken);
                return new Contracts.RiderSessionConditionsDTO(c.SessionId, c.FacilityId, c.Environment, c.Hours, c.AirDensity,
                    c.AirDensityMin, c.AirDensityMax, c.AirDensityEstimated, c.AirDensityReference, c.Pressure, c.Temperature,
                    c.RelativeHumidity, c.TemperatureSource, c.OutsideTemperature, c.OutsideRelativeHumidity);
            });
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<Contracts.RiderConditionsAnalysisDTO> GetAnalysisAsync(Guid? riderId, Guid statisticsItemId, DateTimeOffset? from,
        DateTimeOffset? to, RiderConditionsReference? reference = null, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () =>
        {
            var r = reference ?? new RiderConditionsReference();
            var conditions = r.Current ? "Current" : null;
            var a = riderId is { } rider
                ? await statistics.GetRiderItemConditionsAnalysisAsync(rider, statisticsItemId, r.FacilityId, conditions!, r.AirDensity,
                    r.Elevation, r.Pressure, r.SeaLevelPressure, r.Temperature, r.RelativeHumidity, RiderConditionsRoutes.AnalysisSessions,
                    from, to, cancellationToken)
                : await statistics.GetOwnItemConditionsAnalysisAsync(statisticsItemId, r.FacilityId, conditions!, r.AirDensity, r.Elevation,
                    r.Pressure, r.SeaLevelPressure, r.Temperature, r.RelativeHumidity, RiderConditionsRoutes.AnalysisSessions, from, to,
                    cancellationToken);
            return new Contracts.RiderConditionsAnalysisDTO(a.StatisticsItemId, a.Sessions, a.SessionsWithoutConditions,
                a.Points.Select(p => new Contracts.RiderConditionsPointDTO(p.SessionId, p.EntryId, p.FacilityId, p.TimeEnd,
                    RiderSessionService.Duration(p.Duration), p.Speed, p.AirDensity, p.AirDensityEstimated, p.Pressure, p.Temperature,
                    p.ReferenceAirDensity, RiderSessionService.Duration(p.AdjustedDuration))).ToList(),
                a.Bands.Select(b => new Contracts.RiderConditionsBandDTO(b.AirDensityFrom, b.AirDensityTo, b.Count,
                    RiderSessionService.Duration(b.BestDuration), b.BestSessionId)).ToList(),
                a.BandWidth,
                a.Reference is { } d
                    ? new Contracts.RiderConditionsReferenceDTO(d.Kind, d.Conditions, d.FacilityId, d.AirDensity, d.Time, d.AverageFallback,
                        d.Elevation, d.Pressure, d.Temperature, d.RelativeHumidity,
                        d.Facilities?.Select(f => new Contracts.RiderConditionsReferenceFacilityDTO(f.FacilityId, f.Conditions, f.AirDensity,
                            f.AirDensityEstimated, f.Pressure, f.Temperature, f.RelativeHumidity, f.Time)).ToList())
                    : null);
        });
}
