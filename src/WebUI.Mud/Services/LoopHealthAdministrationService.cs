using System.Text.Json;
using VeloTime.Module.Timing.Client;
using VeloTime.WebUI.Mud.Client.Services;
using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>Reads loop health from Timing for the admin pages. Responses are live and never cached.</summary>
public sealed class LoopHealthAdministrationService(ITimingClient timing) : ILoopHealthAdministrationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<Timing.LoopHealthOverview> GetOverviewAsync(CancellationToken cancellationToken = default, Guid? facilityId = null) =>
        AdministrationClientCall.Execute(async () => Contract<Timing.LoopHealthOverview>(await timing.GetLoopHealthOverviewAsync(facilityId, cancellationToken)));

    public Task<Timing.LoopHealthSeries> GetSeriesAsync(Guid installationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string bucket,
        IReadOnlyCollection<Guid> timingPointIds, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () => Contract<Timing.LoopHealthSeries>(
            await timing.GetLoopHealthSeriesAsync(installationId, fromUtc, toUtc, bucket, timingPointIds, cancellationToken)));

    public Task<IReadOnlyList<Timing.LoopHealthTransponder>> GetTranspondersAsync(Guid installationId, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
        AdministrationClientCall.Execute(async () => (IReadOnlyList<Timing.LoopHealthTransponder>)Contract<List<Timing.LoopHealthTransponder>>(
            await timing.GetLoopHealthTranspondersAsync(installationId, fromUtc, toUtc, cancellationToken)));

    /// <summary>
    /// The generated client types mirror the Timing contract records field for field (same OpenAPI schema), so they are
    /// converted through their JSON form rather than copied by hand.
    /// </summary>
    private static T Contract<T>(object? generated) =>
        JsonSerializer.Deserialize<T>(Newtonsoft.Json.JsonConvert.SerializeObject(generated), Json)
        ?? throw new InvalidDataException("The loop health response is invalid.");
}
