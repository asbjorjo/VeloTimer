using VeloTime.Module.Conditions.Client;
using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Conditions from the Conditions API (api/conditions-contract.md). Its reads are anonymous and already hide
/// facilities without the Website subscription; the answer is the same with or without the user's token. A missing reading, a hidden facility or an
/// unreachable API gives no conditions: the section and the map line simply stay away.
/// </summary>
public sealed class FacilityConditionsService(IConditionsClient client, ILogger<FacilityConditionsService> logger)
    : IFacilityConditionsService
{
    public async Task<FacilityConditionsDTO?> GetAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await client.GetFacilityConditionsAsync(facilityId, cancellationToken);
        }
        catch (ApiException exception) when (exception.StatusCode is 402 or 404)
        {
            return null;
        }
        catch (Exception exception) when (exception is ApiException or HttpRequestException or TaskCanceledException
                                          && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not read conditions for facility {FacilityId}", facilityId);
            return null;
        }
    }

    public async Task<FacilityConditionsForecastDTO?> GetForecastAsync(Guid facilityId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await client.GetFacilityConditionsForecastAsync(facilityId, cancellationToken);
        }
        catch (ApiException exception) when (exception.StatusCode is 402 or 404)
        {
            return null;
        }
        catch (Exception exception) when (exception is ApiException or HttpRequestException or TaskCanceledException
                                          && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not read the forecast for facility {FacilityId}", facilityId);
            return null;
        }
    }

    public async Task<IReadOnlyList<FacilityConditionsDTO>> GetManyAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken cancellationToken = default)
    {
        if (facilityIds.Count == 0) return [];
        try
        {
            return [.. await client.ListFacilityConditionsAsync(facilityIds.Distinct().Take(ConditionsRoutes.MaximumBatch), cancellationToken)];
        }
        catch (Exception exception) when (exception is ApiException or HttpRequestException or TaskCanceledException
                                          && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Could not read conditions for {Count} facilities", facilityIds.Count);
            return [];
        }
    }
}
