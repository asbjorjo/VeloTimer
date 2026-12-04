using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeloTime.Module.Displays.Assets;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Displays.Mapping;
using VeloTime.Module.Displays.Model;
using VeloTime.Module.Displays.Storage;

namespace VeloTime.Module.Displays.Service;

/// <summary>Stored asset bytes and the metadata needed to serve them.</summary>
public sealed record DisplayAssetContent(string ContentType, string Sha256, byte[] Bytes);

public sealed class DisplayAssetService(DisplaysDbContext db, TimeProvider clock)
{
    /// <summary>Base64 text longer than this cannot decode to at most MaximumAssetBytes.</summary>
    private const int MaximumBase64Length = (DisplayLimits.MaximumAssetBytes + 2) / 3 * 4;

    public async Task<IReadOnlyList<DisplayAssetDTO>> ListAsync(CancellationToken ct = default) =>
        await db.Assets.AsNoTracking().OrderBy(a => a.Name).ThenBy(a => a.Id)
            .Select(a => new DisplayAssetDTO(a.Id, a.Name, a.ContentType, a.Bytes.Length, a.Width, a.Height, a.Sha256, a.UploadedAtUtc))
            .ToListAsync(ct);

    public async Task<DisplayAssetUploadDTO> UploadAsync(UploadDisplayAssetRequest request, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var name = Name(errors, request.Name);
        var bytes = Decode(errors, request.Data);
        InspectedAsset? inspected = null;
        if (bytes is not null)
        {
            try
            {
                inspected = AssetInspector.Inspect(bytes);
            }
            catch (AssetRejectedException e)
            {
                errors["data"] = [e.Code];
            }
        }
        if (inspected is not null && !string.IsNullOrWhiteSpace(request.ContentType) &&
            !SameType(request.ContentType, inspected.ContentType))
            errors["contentType"] = [AssetMismatch];
        if (errors.Count > 0) throw new DisplayValidationException(errors);

        var asset = new DisplayAsset
        {
            Id = Guid.CreateVersion7(), Name = name!, ContentType = inspected!.ContentType, Bytes = inspected.Bytes,
            Width = inspected.Width, Height = inspected.Height, Sha256 = inspected.Sha256,
            UploadedAtUtc = DisplayMapper.Microseconds(clock.GetUtcNow())
        };
        db.Assets.Add(asset);
        await db.SaveChangesAsync(ct);
        return new(asset.ToDto(), inspected.Removed.Count > 0, inspected.Removed);
    }

    /// <summary>Validation code when the declared content type disagrees with the detected one.</summary>
    public const string AssetMismatch = "mismatch";

    /// <summary>Needs the platform, or <c>displays.manage</c> at every facility whose displays use the asset.</summary>
    public async Task<DisplayAssetDTO> RenameAsync(Guid id, RenameDisplayAssetRequest request, DisplayAccess access, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var name = Name(errors, request.Name);
        if (errors.Count > 0) throw new DisplayValidationException(errors);
        await RequireManagesEveryUse(id, access, ct);
        var updated = await db.Assets.Where(a => a.Id == id).ExecuteUpdateAsync(a => a.SetProperty(x => x.Name, name!), ct);
        if (updated == 0) throw new DisplayException(404, DisplayErrorCodes.NotFound);
        return await db.Assets.AsNoTracking().Where(a => a.Id == id)
            .Select(a => new DisplayAssetDTO(a.Id, a.Name, a.ContentType, a.Bytes.Length, a.Width, a.Height, a.Sha256, a.UploadedAtUtc))
            .SingleAsync(ct);
    }

    /// <summary>
    /// Refused with 409 and the referencing displays while any display uses the asset. A caller without the platform
    /// gets 403 first when a display they do not manage uses it, so the 409 never lists other facilities' displays.
    /// </summary>
    public async Task DeleteAsync(Guid id, DisplayAccess access, CancellationToken ct = default)
    {
        await RequireManagesEveryUse(id, access, ct);
        await ThrowIfInUse(id, ct);
        int deleted;
        try
        {
            deleted = await db.Assets.Where(a => a.Id == id).ExecuteDeleteAsync(ct);
        }
        // PostgreSQL 18 reports an ON DELETE RESTRICT violation as 23001, older versions as 23503.
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation)
        {
            await ThrowIfInUse(id, ct);
            // A concurrent save held the asset and has since let it go: still report it as in use, so
            // the caller retries instead of getting a 500.
            throw new DisplayException(409, DisplayErrorCodes.AssetInUse,
                new Dictionary<string, object?> { ["displays"] = Array.Empty<DisplayReferenceDTO>() });
        }
        if (deleted == 0) throw new DisplayException(404, DisplayErrorCodes.NotFound);
    }

    public Task<DisplayAssetContent?> ContentAsync(Guid id, CancellationToken ct = default) =>
        db.Assets.AsNoTracking().Where(a => a.Id == id)
            .Select(a => new DisplayAssetContent(a.ContentType, a.Sha256, a.Bytes)).SingleOrDefaultAsync(ct);

    /// <summary>
    /// Images are shared by every screen. Without the platform, renaming or deleting one needs <c>displays.manage</c>
    /// at the facility of every display that uses it (an unused image qualifies), so nobody can break another
    /// facility's screens.
    /// </summary>
    private async Task RequireManagesEveryUse(Guid id, DisplayAccess access, CancellationToken ct)
    {
        if (access.Facilities is not { } granted) return;
        var foreign = await db.Displays.AsNoTracking()
            .AnyAsync(d => !granted.Contains(d.FacilityId) && db.AssetUses.Any(u => u.DisplayId == d.Id && u.AssetId == id), ct);
        if (foreign) throw DisplayAccess.Forbidden();
    }

    private async Task ThrowIfInUse(Guid id, CancellationToken ct)
    {
        var users = await db.Displays.AsNoTracking()
            .Where(d => db.AssetUses.Any(u => u.DisplayId == d.Id && u.AssetId == id))
            .OrderBy(d => d.Name).Select(d => new DisplayReferenceDTO(d.Id, d.Slug, d.Name)).ToListAsync(ct);
        if (users.Count > 0)
            throw new DisplayException(409, DisplayErrorCodes.AssetInUse, new Dictionary<string, object?> { ["displays"] = users });
    }

    private static string? Name(Dictionary<string, string[]> errors, string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name)) errors["name"] = [DisplayRules.Required];
        else if (name.Length > DisplayLimits.MaximumAssetNameLength) errors["name"] = [DisplayRules.TooLong];
        return name;
    }

    private static byte[]? Decode(Dictionary<string, string[]> errors, string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            errors["data"] = [DisplayRules.Required];
            return null;
        }
        // Accept a data: URL as produced by FileReader.readAsDataURL.
        if (data.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && data.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase) is var marker and > 0)
            data = data[(marker + ";base64,".Length)..];
        if (data.Length > MaximumBase64Length + 4)
        {
            errors["data"] = [AssetRejections.TooLarge];
            return null;
        }
        var buffer = new byte[data.Length * 3 / 4 + 3];
        if (!Convert.TryFromBase64String(data, buffer, out var written))
        {
            errors["data"] = [DisplayRules.Invalid];
            return null;
        }
        return buffer[..written];
    }

    private static bool SameType(string declared, string detected)
    {
        var type = declared.Split(';')[0].Trim().ToLowerInvariant();
        if (type == "image/jpg") type = DisplayContentTypes.Jpeg;
        return type == detected;
    }
}
