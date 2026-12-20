using VeloTime.Module.Conditions.Interface;
using VeloTime.WebUI.Mud.Client.Conditions;

namespace VeloTime.Platform.Test;

/// <summary>Conditions for page tests: none unless a test adds some.</summary>
public sealed class FakeFacilityConditionsService : IFacilityConditionsService
{
    public Dictionary<Guid, FacilityConditionsDTO> Conditions { get; } = [];

    public Task<FacilityConditionsDTO?> GetAsync(Guid facilityId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Conditions.GetValueOrDefault(facilityId));

    public Task<IReadOnlyList<FacilityConditionsDTO>> GetManyAsync(IReadOnlyCollection<Guid> facilityIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FacilityConditionsDTO>>(
            [.. facilityIds.Where(Conditions.ContainsKey).Select(id => Conditions[id])]);
}
