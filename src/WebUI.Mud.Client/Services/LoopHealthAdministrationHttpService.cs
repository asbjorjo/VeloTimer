using System.Globalization;
using Timing = VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public sealed class LoopHealthAdministrationHttpService(HttpClient httpClient) : ILoopHealthAdministrationService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<Timing.LoopHealthOverview> GetOverviewAsync(CancellationToken cancellationToken = default, Guid? facilityId = null) =>
        await client.SendAsync<Timing.LoopHealthOverview>(HttpMethod.Get,
            facilityId is { } facility ? $"api/admin/timing/loop-health?facilityId={facility}" : "api/admin/timing/loop-health", null, cancellationToken)
        ?? throw new HttpRequestException("The loop health overview is missing.");

    public async Task<Timing.LoopHealthSeries> GetSeriesAsync(Guid installationId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string bucket,
        IReadOnlyCollection<Guid> timingPointIds, CancellationToken cancellationToken = default)
    {
        var query = Range(fromUtc, toUtc) + $"&bucket={Uri.EscapeDataString(bucket)}"
            + string.Concat(timingPointIds.Select(id => $"&timingPointId={id}"));
        return await client.SendAsync<Timing.LoopHealthSeries>(HttpMethod.Get,
                $"api/admin/timing/installations/{installationId}/loop-health?{query}", null, cancellationToken)
            ?? throw new HttpRequestException("The loop health series is missing.");
    }

    public async Task<IReadOnlyList<Timing.LoopHealthTransponder>> GetTranspondersAsync(Guid installationId, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Timing.LoopHealthTransponder>>(HttpMethod.Get,
            $"api/admin/timing/installations/{installationId}/loop-health/transponders?{Range(fromUtc, toUtc)}", null, cancellationToken) ?? [];

    private static string Range(DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
        $"fromUtc={Uri.EscapeDataString(fromUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}" +
        $"&toUtc={Uri.EscapeDataString(toUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}";
}
