using VeloTime.WebUI.Mud.Client.ViewModel;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// Human-readable lookups for administrator pickers and tables, so pages never ask for or show raw IDs.
/// Available to every administrator role.
/// </summary>
public interface IAdminLookupService
{
    /// <summary>Pages of 10 transponders whose label, code, system ID or owner profile name matches.</summary>
    Task<TransponderOptionPage> SearchTranspondersAsync(string search, int page = 0, CancellationToken cancellationToken = default);

    /// <summary>Resolves at most 100 transponder IDs; unknown IDs are left out.</summary>
    Task<IReadOnlyList<TransponderOption>> ResolveTranspondersAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>Resolves at most 100 user IDs to Statistics profile names.</summary>
    Task<IReadOnlyList<UserNameOption>> ResolveUserNamesAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);
}
