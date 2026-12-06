using VeloTime.Module.Access.Interface;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Services;

/// <summary>
/// Derny transponders per facility through Statistics, with the user's token. Facilities.Admin is the entry gate;
/// Statistics checks <c>facility.manage</c> on the facility (403 otherwise).
/// </summary>
public sealed class DernyTransponderService(IStatisticsClient statistics, WebUiCache cache) : IDernyTransponderService
{
    public Task<IReadOnlyList<Guid>> ListAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        Call(() => statistics.ListDernyTranspondersAsync(facilityId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<Guid>> AddAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default) =>
        Call(() => statistics.AddDernyTransponderAsync(facilityId, transponderId, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<Guid>> RemoveAsync(Guid facilityId, Guid transponderId, CancellationToken cancellationToken = default) =>
        Call(() => statistics.RemoveDernyTransponderAsync(facilityId, transponderId, cancellationToken), cancellationToken);

    private Task<IReadOnlyList<Guid>> Call(Func<Task<DernyTranspondersDTO>> action, CancellationToken cancellationToken) =>
        AdministrationClientCall.Execute(async () =>
        {
            await cache.RequirePolicyAsync(AccessPolicies.Facilities, cancellationToken);
            var response = await action() ?? throw new InvalidDataException("The derny transponders response is missing.");
            return (IReadOnlyList<Guid>)(response.Transponders ?? []).Where(t => t is not null).Select(t => t.TransponderId).ToList();
        });
}
