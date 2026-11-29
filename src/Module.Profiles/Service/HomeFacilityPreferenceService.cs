using Microsoft.EntityFrameworkCore;
using VeloTime.Module.Profiles.Interface.Data;
using VeloTime.Module.Profiles.Storage;

namespace VeloTime.Module.Profiles.Service;

/// <summary>Persists the home facility for an identity. Profiles does not own facilities, so any non-empty ID is stored as given.</summary>
public sealed class HomeFacilityPreferenceService(ProfilesDbContext storage)
{
    public async Task<HomeFacilityPreferenceDTO> GetAsync(string issuer, string subject, CancellationToken cancellationToken = default)
    {
        var facilityId = await storage.HomeFacilityPreferences.AsNoTracking()
            .Where(item => item.Issuer == issuer && item.Subject == subject)
            .Select(item => (Guid?)item.FacilityId)
            .SingleOrDefaultAsync(cancellationToken);
        return new HomeFacilityPreferenceDTO(facilityId);
    }

    public async Task<HomeFacilityPreferenceDTO> SetAsync(string issuer, string subject, Guid? facilityId,
        CancellationToken cancellationToken = default)
    {
        if (facilityId == Guid.Empty)
            throw new ArgumentException("The home facility must be a non-empty ID or null.", nameof(facilityId));

        if (facilityId is not { } id)
        {
            await storage.HomeFacilityPreferences
                .Where(item => item.Issuer == issuer && item.Subject == subject)
                .ExecuteDeleteAsync(cancellationToken);
            return new HomeFacilityPreferenceDTO(null);
        }

        // PostgreSQL arbitrates concurrent first writes using the composite primary key; values are SQL parameters.
        await storage.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO profiles.home_facility_preference (issuer, subject, facility_id)
            VALUES ({issuer}, {subject}, {id})
            ON CONFLICT (issuer, subject) DO UPDATE SET facility_id = EXCLUDED.facility_id", cancellationToken);
        return new HomeFacilityPreferenceDTO(id);
    }
}
