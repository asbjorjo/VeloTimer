namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>
/// The transponders marked as a derny at a facility (api/statistics-derny-contract.md). Facility admins
/// (<c>facility.manage</c> on the facility) read and change them; a change recomputes the facility's times in the
/// background, so derny-paced marks follow within minutes.
/// </summary>
public interface IDernyTransponderService
{
    Task<IReadOnlyList<Guid>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> AddAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> RemoveAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default);
}

public sealed class DernyTransponderHttpService(HttpClient httpClient) : IDernyTransponderService
{
    private readonly AdministrationHttpClient client = new(httpClient);

    public async Task<IReadOnlyList<Guid>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Guid>>(HttpMethod.Get, Path(facilityId), null, cancellationToken) ?? [];

    public async Task<IReadOnlyList<Guid>> AddAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Guid>>(HttpMethod.Put, $"{Path(facilityId)}/{transponderId}", null, cancellationToken) ?? [];

    public async Task<IReadOnlyList<Guid>> RemoveAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default) =>
        await client.SendAsync<List<Guid>>(HttpMethod.Delete, $"{Path(facilityId)}/{transponderId}", null, cancellationToken) ?? [];

    private static string Path(Guid facilityId) => $"api/admin/facilities/{facilityId}/derny-transponders";
}
