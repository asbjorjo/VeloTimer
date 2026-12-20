using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Client.Conditions;

/// <summary>
/// A rider's results against atmospheric conditions (docs/atmospheric-conditions-plan.md, phase 3). <c>riderId</c> null
/// is the signed-in rider; a rider id reads that rider as their coach, as <see cref="IRiderSessionService"/> does.
/// </summary>
public interface IRiderConditionsService
{
    /// <summary>The conditions during a session; null when none were recorded or the session is not the rider's.</summary>
    Task<RiderSessionConditionsDTO?> GetSessionAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>The rider's best result per session for an item against air density; <paramref name="from"/>/<paramref name="to"/>
    /// keep sessions overlapping that range.</summary>
    Task<RiderConditionsAnalysisDTO> GetAnalysisAsync(Guid? riderId, Guid statisticsItemId, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken cancellationToken = default);
}

/// <summary>Shared routes for the BFF and its browser client.</summary>
public static class RiderConditionsRoutes
{
    /// <summary>Sessions the analysis reads at most, newest first.</summary>
    public const int AnalysisSessions = 200;

    public static string SessionUrl(Guid sessionId, Guid? riderId = null) =>
        $"{RiderSessionRoutes.SessionsUrl(riderId)}/{sessionId:D}/conditions";

    public static string AnalysisUrl(Guid statisticsItemId, Guid? riderId = null, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        $"{RiderSessionRoutes.Root(riderId)}/items/{statisticsItemId:D}/conditions?limit={AnalysisSessions}"
        + (from is { } start ? $"&from={Instant(start)}" : "")
        + (to is { } end ? $"&to={Instant(end)}" : "");

    /// <summary>The Conditions analysis page, for the signed-in rider or, under <c>/coach/riders/{id}</c>, a coached rider.</summary>
    public static string Page(Guid? riderId) => riderId is { } rider ? $"{RiderRoutes.CoachRider(rider)}/conditions" : RiderRoutes.Conditions;

    private static string Instant(DateTimeOffset value) =>
        Uri.EscapeDataString(value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
}

/// <summary>The rider's conditions from the WebUI host.</summary>
public sealed class RiderConditionsHttpService(HttpClient httpClient) : IRiderConditionsService
{
    public async Task<RiderSessionConditionsDTO?> GetSessionAsync(Guid? riderId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(RiderConditionsRoutes.SessionUrl(sessionId, riderId), cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RiderSessionConditionsDTO>(cancellationToken);
    }

    public async Task<RiderConditionsAnalysisDTO> GetAnalysisAsync(Guid? riderId, Guid statisticsItemId, DateTimeOffset? from,
        DateTimeOffset? to, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<RiderConditionsAnalysisDTO>(RiderConditionsRoutes.AnalysisUrl(statisticsItemId, riderId, from, to),
            cancellationToken)
        ?? new RiderConditionsAnalysisDTO(statisticsItemId, 0, 0, [], [], 0.01);
}
