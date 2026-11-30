using System.Security.Claims;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Access.Service;
using VeloTime.Module.Common;

namespace VeloTime.Module.Access.Api;

/// <summary>Inside Access the snapshot comes from the database, not from a call to itself.</summary>
public sealed class LocalAccessSnapshotSource(AccessService service) : IAccessSnapshotSource
{
    public async Task<AccessSnapshotDTO> LoadAsync(ClaimsPrincipal user, CancellationToken cancellationToken) =>
        AdministrationAuthorization.UserId(user) is { } id ? await service.SnapshotAsync(id, cancellationToken) : AccessSnapshotDTO.Empty(Guid.Empty);
}
