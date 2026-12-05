namespace VeloTime.Module.Statistics.Interface.Data;

/// <summary>
/// A transponder marked as a derny at a facility (api/statistics-derny-contract.md). Times at the facility that overlap
/// its periods on track are derny-paced.
/// </summary>
public sealed record DernyTransponderDTO(Guid TransponderId, DateTimeOffset CreatedAtUtc);

public sealed record DernyTranspondersDTO(Guid FacilityId, IReadOnlyList<DernyTransponderDTO> Transponders);

public static class DernyTransponderLimits
{
    /// <summary>Most derny transponders one facility can have.</summary>
    public const int MaximumPerFacility = 20;
}
