using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Export.Interface;
using VeloTime.Module.Export.Storage;

namespace VeloTime.Module.Export.Service;

/// <summary>Riders' saved lap points per facility (api/export-contract.md "Laps").</summary>
public sealed class ExportLapPointService(ExportDbContext storage, TimeProvider time)
{
    public async Task<IReadOnlyList<ExportLapPointsDTO>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await storage.LapPointChoices.AsNoTracking()
            .Where(choice => choice.UserId == userId)
            .OrderBy(choice => choice.FacilityId)
            .Select(choice => new ExportLapPointsDTO(choice.FacilityId, choice.CoursePointIds))
            .ToListAsync(cancellationToken);

    /// <summary>Replaces the rider's choice for a facility; no points removes it. Export does not know the course, so points
    /// are not checked against it: ones a session never passed are ignored when its laps are split.</summary>
    /// <exception cref="ArgumentException">Too many points or facilities, or an empty id.</exception>
    public async Task<ExportLapPointsDTO> SaveAsync(Guid userId, Guid facilityId, UpdateExportLapPointsRequest request,
        CancellationToken cancellationToken)
    {
        if (facilityId == Guid.Empty || request.CoursePointIds is null || request.CoursePointIds.Contains(Guid.Empty)
            || request.CoursePointIds.Count > ExportLimits.MaximumLapPoints)
            throw new ArgumentException($"Send a facility and at most {ExportLimits.MaximumLapPoints} course points.");
        var points = request.CoursePointIds.Distinct().ToArray();
        if (points.Length == 0)
        {
            await storage.LapPointChoices.Where(choice => choice.UserId == userId && choice.FacilityId == facilityId)
                .ExecuteDeleteAsync(cancellationToken);
            return new(facilityId, points);
        }
        if (await storage.LapPointChoices.CountAsync(choice => choice.UserId == userId && choice.FacilityId != facilityId, cancellationToken)
            >= ExportLimits.MaximumLapPointFacilities)
            throw new ArgumentException($"Lap points can be saved for at most {ExportLimits.MaximumLapPointFacilities} facilities.");
        var now = time.GetUtcNow().UtcDateTime;
        // One statement, so two saves at once can't collide on the key.
        await storage.Database.ExecuteSqlAsync($"""
            INSERT INTO export.lap_point_choice (user_id, facility_id, course_point_ids, updated_at)
            VALUES ({userId}, {facilityId}, {points}, {now})
            ON CONFLICT (user_id, facility_id) DO UPDATE
            SET course_point_ids = EXCLUDED.course_point_ids, updated_at = EXCLUDED.updated_at
            """, cancellationToken);
        return new(facilityId, points);
    }
}
