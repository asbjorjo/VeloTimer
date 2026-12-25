namespace VeloTime.Module.Export.Model;

/// <summary>
/// The course points a rider's exported laps start at for one facility (api/export-contract.md "Laps"). Belongs to the
/// rider rather than to a connection: file downloads use it too, and it survives disconnecting a service. No row means the
/// layout's lap line.
/// </summary>
public class ExportLapPointChoice
{
    public Guid UserId { get; init; }
    public Guid FacilityId { get; init; }
    public Guid[] CoursePointIds { get; set; } = [];
    public DateTime UpdatedAt { get; set; }
}
