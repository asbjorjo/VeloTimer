using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeloTime.Module.Common;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Displays.Mapping;
using VeloTime.Module.Displays.Model;
using VeloTime.Module.Displays.Storage;

namespace VeloTime.Module.Displays.Service;

/// <summary>Who may open a facility's info screens: by the viewer's address, by a secret link, or both.</summary>
public sealed class FacilityScreenAccessService(DisplaysDbContext db, IAdministrationReferences references, TimeProvider clock)
{
    public async Task<FacilityScreenAccessDTO> GetAsync(Guid facilityId, DisplayAccess access, CancellationToken ct = default)
    {
        access.Require(facilityId);
        return await db.ScreenAccess.AsNoTracking().SingleOrDefaultAsync(a => a.FacilityId == facilityId, ct) is { } row
            ? ToDto(row) : new(facilityId, 0, [], null);
    }

    /// <summary>The rule of an enabled display, open when its facility has none; 404 for unknown or disabled slugs.</summary>
    public async Task<DisplayAccessRuleDTO> GetRuleAsync(string slug, CancellationToken ct = default)
    {
        var display = DisplayRules.IsValidSlug(slug)
            ? await db.Displays.AsNoTracking().Where(d => d.Slug == slug && d.IsEnabled)
                .Select(d => new { d.FacilityId, Rule = db.ScreenAccess.Where(a => a.FacilityId == d.FacilityId).Select(a => new { a.Networks, a.Key }).FirstOrDefault() })
                .SingleOrDefaultAsync(ct)
            : null;
        if (display is null) throw new DisplayException(404, DisplayErrorCodes.NotFound);
        return new(display.Rule?.Networks ?? [], display.Rule?.Key is { } key ? DisplayNetworks.Hash(key) : null, display.FacilityId);
    }

    public async Task<FacilityScreenAccessDTO> UpdateAsync(Guid facilityId, UpdateFacilityScreenAccessRequest request, string? author,
        DisplayAccess access, CancellationToken ct = default)
    {
        access.Require(facilityId);
        var networks = DisplayNetworks.Normalize(request.Networks, out var errors);
        if (errors.Count > 0) throw new DisplayValidationException(errors);
        var row = await db.ScreenAccess.SingleOrDefaultAsync(a => a.FacilityId == facilityId, ct);
        if ((row?.Version ?? 0) != request.ExpectedVersion) throw new DisplayException(409, DisplayErrorCodes.VersionConflict);
        if (row is null)
        {
            await RequireFacility(facilityId, ct);
            db.ScreenAccess.Add(row = new() { FacilityId = facilityId });
        }
        else row.Version++;
        row.Networks = networks.ToArray();
        row.Key = !request.UseKey ? null : request.NewKey || row.Key is null ? DisplayNetworks.CreateKey() : row.Key;
        row.UpdatedAtUtc = DisplayMapper.Microseconds(clock.GetUtcNow());
        row.UpdatedBy = author;
        try { await db.SaveChangesAsync(ct); }
        catch (Exception e) when (e is DbUpdateConcurrencyException
            or DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } })
        {
            throw new DisplayException(409, DisplayErrorCodes.VersionConflict);
        }
        return ToDto(row);
    }

    private async Task RequireFacility(Guid facilityId, CancellationToken ct)
    {
        try
        {
            if (await references.GetAsync("facilities", "facilities", facilityId, ct) is null)
                throw new DisplayValidationException(new Dictionary<string, string[]> { ["facilityId"] = [DisplayRules.NotFound] });
        }
        catch (ReferenceUnavailableException)
        {
            throw new DisplayException(503, DisplayErrorCodes.DependencyUnavailable);
        }
    }

    private static FacilityScreenAccessDTO ToDto(FacilityScreenAccess row) =>
        new(row.FacilityId, row.Version, row.Networks, row.Key, row.UpdatedAtUtc, row.UpdatedBy);
}
