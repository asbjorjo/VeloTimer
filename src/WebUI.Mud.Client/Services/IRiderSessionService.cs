using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>The signed-in rider's own riding sessions (docs/rider-sessions-plan.md). Quantities are SI units.</summary>
public interface IRiderSessionService
{
    Task<RiderSessionsPageDTO> ListAsync(Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>The session, or null when it is unknown or another rider's.</summary>
    Task<RiderSessionDetailDTO?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RiderSessionEntryDTO>> GetEntriesAsync(Guid id, Guid? statisticsItemId, CancellationToken cancellationToken = default);

    Task<RiderSessionSamplesDTO> GetSamplesAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The rider's best per session for one item over their latest sessions, oldest first.</summary>
    Task<RiderItemTrendDTO> GetTrendAsync(Guid statisticsItemId, int limit, CancellationToken cancellationToken = default);

    /// <summary>The rider's selected statistics items in their order; empty means every item ridden.</summary>
    Task<IReadOnlyList<Guid>> GetSelectedItemsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Guid>> SaveSelectedItemsAsync(IReadOnlyList<Guid> statisticsItemIds, CancellationToken cancellationToken = default);
}

/// <summary>Shared routes and query building for the BFF and its browser client.</summary>
public static class RiderSessionRoutes
{
    public const string Sessions = "api/me/sessions";
    public const string SelectedItems = "api/me/session-items";
    public const int TrendSessions = 30;

    public static string TrendUrl(Guid statisticsItemId, int limit) => $"api/me/items/{statisticsItemId:D}/session-bests?limit={limit}";

    /// <summary>The session's results as CSV, served by the BFF as a file download.</summary>
    public static string CsvUrl(Guid sessionId) => $"{Sessions}/{sessionId:D}/entries.csv";
    public const int PageSize = 20;

    public static string ListUrl(Guid? facilityId, DateTimeOffset? from, DateTimeOffset? to, int offset, int pageSize)
    {
        var query = new List<string> { $"offset={offset}", $"pageSize={pageSize}" };
        if (facilityId is { } facility) query.Add($"facilityId={facility:D}");
        if (from is { } start) query.Add($"from={Uri.EscapeDataString(start.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture))}");
        if (to is { } end) query.Add($"to={Uri.EscapeDataString(end.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture))}");
        return $"{Sessions}?{string.Join('&', query)}";
    }
}
