using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Profiles.Storage;

namespace VeloTime.Module.Profiles.Service;

/// <summary>Persists the admin Overview facility for an identity. Profiles does not own facilities, so any non-empty ID is stored as given.</summary>
public sealed class AdminFacilityPreferenceService(ProfilesDbContext storage)
{
    public async Task<AdminFacilityPreferenceDTO> GetAsync(string issuer, string subject, CancellationToken cancellationToken = default)
    {
        var facilityId = await storage.AdminFacilityPreferences.AsNoTracking()
            .Where(item => item.Issuer == issuer && item.Subject == subject)
            .Select(item => (Guid?)item.FacilityId)
            .SingleOrDefaultAsync(cancellationToken);
        return new AdminFacilityPreferenceDTO(facilityId);
    }

    public async Task<AdminFacilityPreferenceDTO> SetAsync(string issuer, string subject, Guid? facilityId,
        CancellationToken cancellationToken = default)
    {
        if (facilityId == Guid.Empty)
            throw new ArgumentException("The admin facility must be a non-empty ID or null.", nameof(facilityId));

        if (facilityId is not { } id)
        {
            await storage.AdminFacilityPreferences
                .Where(item => item.Issuer == issuer && item.Subject == subject)
                .ExecuteDeleteAsync(cancellationToken);
            return new AdminFacilityPreferenceDTO(null);
        }

        // PostgreSQL arbitrates concurrent first writes using the composite primary key; values are SQL parameters.
        await storage.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO profiles.admin_facility_preference (issuer, subject, facility_id)
            VALUES ({issuer}, {subject}, {id})
            ON CONFLICT (issuer, subject) DO UPDATE SET facility_id = EXCLUDED.facility_id", cancellationToken);
        return new AdminFacilityPreferenceDTO(id);
    }
}
