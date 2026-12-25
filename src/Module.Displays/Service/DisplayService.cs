using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeloTime.Module.Common;
using VeloTime.Module.Displays.Content;
using VeloTime.Module.Displays.Interface;
using VeloTime.Module.Displays.Interface.Data;
using VeloTime.Module.Displays.Mapping;
using VeloTime.Module.Displays.Model;
using VeloTime.Module.Displays.Storage;
using VeloTime.Module.Facilities.Interface;
using VeloTime.Module.Facilities.Interface.Data;

namespace VeloTime.Module.Displays.Service;

/// <summary>
/// Admin CRUD for displays, the anonymous reads by slug (configuration and composed content) and the draft preview.
/// A save replaces the whole display atomically.
/// </summary>
public sealed class DisplayService(DisplaysDbContext db, IAdministrationReferences references, TimeProvider clock,
    DisplayContentComposer composer, DisplayLastSeen lastSeen, IFacilityVisibility visibility)
{
    /// <summary>Displays the caller may manage, optionally at one facility.</summary>
    public async Task<IReadOnlyList<DisplaySummaryDTO>> ListAsync(DisplayAccess access, Guid? facilityId = null, CancellationToken ct = default)
    {
        var query = db.Displays.AsNoTracking();
        if (facilityId is { } facility) query = query.Where(d => d.FacilityId == facility);
        if (access.Facilities is { } granted) query = query.Where(d => granted.Contains(d.FacilityId));
        var rows = await query.OrderBy(d => d.Name).ThenBy(d => d.Slug)
            .Select(d => new DisplaySummaryDTO(d.Id, d.FacilityId, d.Slug, d.Name, d.IsEnabled, d.Pages.Count, d.Version,
                d.UpdatedAtUtc, d.UpdatedBy, null, false, null))
            .ToListAsync(ct);
        var facilities = rows.Select(r => r.FacilityId).Distinct().ToArray();
        var rules = await db.ScreenAccess.AsNoTracking().Where(a => facilities.Contains(a.FacilityId)).ToDictionaryAsync(a => a.FacilityId, ct);
        var seen = await lastSeen.GetManyAsync(rows.Select(r => r.Id), ct);
        return rows.Select(r => rules.TryGetValue(r.FacilityId, out var rule)
            ? r with { LastSeenUtc = seen[r.Id], IsRestricted = rule.Key is not null || rule.Networks.Length > 0, ScreenKey = rule.Key }
            : r with { LastSeenUtc = seen[r.Id] }).ToList();
    }

    public async Task<DisplayAdministrationDTO> GetAsync(Guid id, DisplayAccess access, CancellationToken ct = default)
    {
        var display = await Load(id, tracking: false, ct);
        access.Require(display.FacilityId);
        return display.ToAdministrationDto() with { LastSeenUtc = await lastSeen.GetAsync(id, ct), ScreenKey = await ScreenKey(display.FacilityId, ct) };
    }

    private Task<string?> ScreenKey(Guid facilityId, CancellationToken ct) =>
        db.ScreenAccess.AsNoTracking().Where(a => a.FacilityId == facilityId).Select(a => a.Key).SingleOrDefaultAsync(ct);

    /// <summary>
    /// The composed content of an enabled display (404 for unknown or disabled slugs). Records "last seen" in the
    /// cache, best effort.
    /// </summary>
    public async Task<DisplayContentDTO> GetContentAsync(string slug, CancellationToken ct = default)
    {
        var display = await GetPublicAsync(slug, ct);
        await lastSeen.RecordAsync(display.Id, ct);
        // Facility subscriptions (docs/facility-subscription-plan.md, phase 3): without Info screens (and Website) in
        // effect the screen gets no data, only the inactive state, and keeps polling so it comes back by itself.
        if (!await InfoScreensInEffectAsync(display.FacilityId, ct)) return Inactive(display);
        return await composer.ComposeAsync(display, ct);
    }

    /// <summary>Whether Info screens are in effect at <paramref name="facilityId"/>; 503 while Facilities never answered.</summary>
    private async Task<bool> InfoScreensInEffectAsync(Guid facilityId, CancellationToken ct)
    {
        try
        {
            return await visibility.IsVisibleAsync(facilityId, FacilityFeatures.Displays, clock, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not DisplayException)
        {
            throw new DisplayException(503, DisplayErrorCodes.DependencyUnavailable);
        }
    }

    /// <summary>An inactive screen: its settings for the frame, no pages and no facility data.</summary>
    private DisplayContentDTO Inactive(PublicDisplayDTO display) =>
        new(display.Id, display.Version, display.Slug, display.Name, display.Theme, display.Language, display.RefreshSeconds,
            display.TimeZone, new DisplayContentFacilityDTO(display.FacilityId, null), display.Header,
            display.Footer with { SponsorAssetIds = display.Footer.SponsorAssetIds ?? [] }, [], clock.GetUtcNow(), IsInactive: true);

    /// <summary>The saved configuration of an enabled display; 404 for unknown or disabled slugs.</summary>
    public async Task<PublicDisplayDTO> GetPublicAsync(string slug, CancellationToken ct = default)
    {
        if (!DisplayRules.IsValidSlug(slug)) throw new DisplayException(404, DisplayErrorCodes.NotFound);
        var display = await WithChildren(db.Displays.AsNoTracking()).SingleOrDefaultAsync(d => d.Slug == slug && d.IsEnabled, ct)
            ?? throw new DisplayException(404, DisplayErrorCodes.NotFound);
        return display.ToPublicDto();
    }

    /// <summary>Validates and normalises a draft, then composes it with live data without saving anything.</summary>
    public async Task<DisplayContentDTO> PreviewAsync(DisplayDraftDTO draft, DisplayAccess access, CancellationToken ct = default)
    {
        var normalised = Normalize(draft);
        access.Require(normalised.FacilityId);
        await RequireAssets(normalised, ct);
        // Editors keep previewing while the facility is inactive (decision 4); the flag drives the editor's banner.
        var content = await composer.ComposePreviewAsync(normalised, ct);
        bool inEffect;
        try { inEffect = await visibility.IsVisibleAsync(normalised.FacilityId, FacilityFeatures.Displays, clock, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { inEffect = true; }
        return inEffect ? content : content with { IsInactive = true };
    }

    public async Task<DisplayAdministrationDTO> CreateAsync(DisplayDraftDTO draft, string? author, DisplayAccess access, CancellationToken ct = default)
    {
        var normalised = Normalize(draft);
        access.Require(normalised.FacilityId);
        await RequireAssets(normalised, ct);
        await RequireFacility(normalised.FacilityId, ct);
        await RequireFreeSlug(normalised.Slug, null, ct);

        var display = new Display { Id = Guid.CreateVersion7(), Slug = "", Name = "" };
        display.Apply(normalised);
        display.Pages = normalised.ToPages(display.Id, new HashSet<Guid>());
        display.AssetUses = Uses(normalised, display.Id);
        display.UpdatedAtUtc = DisplayMapper.Microseconds(clock.GetUtcNow());
        display.UpdatedBy = author;
        db.Displays.Add(display);
        await Save(normalised.Slug, ct);
        return display.ToAdministrationDto() with { ScreenKey = await ScreenKey(display.FacilityId, ct) };
    }

    /// <summary>Needs <c>displays.manage</c> on the display's facility and, when moving it, on the target facility.</summary>
    public async Task<DisplayAdministrationDTO> UpdateAsync(Guid id, UpdateDisplayRequest request, string? author, DisplayAccess access,
        CancellationToken ct = default)
    {
        var normalised = Normalize(request.Display);
        var display = await db.Displays.SingleOrDefaultAsync(d => d.Id == id, ct)
            ?? throw new DisplayException(404, DisplayErrorCodes.NotFound);
        access.Require(display.FacilityId);
        access.Require(normalised.FacilityId);
        if (display.Version != request.ExpectedVersion) throw new DisplayException(409, DisplayErrorCodes.VersionConflict);
        await RequireAssets(normalised, ct);
        if (display.FacilityId != normalised.FacilityId) await RequireFacility(normalised.FacilityId, ct);
        await RequireFreeSlug(normalised.Slug, id, ct);

        var reusable = (await db.Pages.Where(p => p.DisplayId == id).Select(p => p.Id).ToListAsync(ct))
            .Concat(await db.Panels.Where(p => db.Pages.Any(page => page.Id == p.PageId && page.DisplayId == id)).Select(p => p.Id).ToListAsync(ct))
            .ToHashSet();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        display.Apply(normalised);
        display.Version++;
        display.UpdatedAtUtc = DisplayMapper.Microseconds(clock.GetUtcNow());
        display.UpdatedBy = author;
        // The versioned row update runs first: it takes the row lock and fails a concurrent writer with 409.
        try
        {
            await Save(normalised.Slug, ct);
        }
        catch (DisplayException e) when (e.Code == DisplayErrorCodes.VersionConflict)
        {
            // No row matched: when another admin deleted the display meanwhile, say so instead of 409.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (!await db.Displays.AsNoTracking().AnyAsync(d => d.Id == id, ct))
                throw new DisplayException(404, DisplayErrorCodes.NotFound);
            throw;
        }

        await db.Pages.Where(p => p.DisplayId == id).ExecuteDeleteAsync(ct);
        await db.AssetUses.Where(u => u.DisplayId == id).ExecuteDeleteAsync(ct);
        var pages = normalised.ToPages(id, reusable);
        var uses = Uses(normalised, id);
        db.Pages.AddRange(pages);
        db.AssetUses.AddRange(uses);
        await Save(normalised.Slug, ct);
        await transaction.CommitAsync(ct);

        display.Pages = pages;
        return display.ToAdministrationDto() with { LastSeenUtc = await lastSeen.GetAsync(id, ct), ScreenKey = await ScreenKey(display.FacilityId, ct) };
    }

    /// <summary>The copy stays at the source's facility, so one facility check covers both.</summary>
    public async Task<DisplayAdministrationDTO> DuplicateAsync(Guid id, DuplicateDisplayRequest request, string? author, DisplayAccess access,
        CancellationToken ct = default)
    {
        var source = await Load(id, tracking: false, ct);
        access.Require(source.FacilityId);
        var draft = source.ToDraft();
        var name = request.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = $"{source.Name} (copy)";
            if (name.Length > DisplayLimits.MaximumNameLength) name = name[..DisplayLimits.MaximumNameLength];
        }
        var copy = draft with
        {
            // A copy starts disabled, so it is not public at its new slug before an admin has checked it.
            Slug = request.Slug, Name = name, IsEnabled = false,
            Pages = draft.Pages.Select(p => p with { Id = null, Panels = p.Panels.Select(x => x with { Id = null }).ToArray() }).ToArray()
        };
        return await CreateAsync(copy, author, access, ct);
    }

    public async Task DeleteAsync(Guid id, DisplayAccess access, CancellationToken ct = default)
    {
        var facilityId = await db.Displays.AsNoTracking().Where(d => d.Id == id).Select(d => (Guid?)d.FacilityId).SingleOrDefaultAsync(ct)
            ?? throw new DisplayException(404, DisplayErrorCodes.NotFound);
        access.Require(facilityId);
        // Scoped to the checked facility, so a display moved meanwhile is not deleted on a stale check.
        if (await db.Displays.Where(d => d.Id == id && d.FacilityId == facilityId).ExecuteDeleteAsync(ct) == 0)
            throw new DisplayException(404, DisplayErrorCodes.NotFound);
    }

    /// <summary>Displays bound to a facility, for the facility deletion check.</summary>
    public async Task<DependencySummary> FacilityDependenciesAsync(Guid facilityId, CancellationToken ct = default)
    {
        var names = await db.Displays.AsNoTracking().Where(d => d.FacilityId == facilityId)
            .OrderBy(d => d.Name).Select(d => d.Name).ToListAsync(ct);
        return new(names.Count, names.Count == 0
            ? "This facility has no info screens."
            : $"This facility has {names.Count} info screen(s): {string.Join(", ", names)}.");
    }

    private static IQueryable<Display> WithChildren(IQueryable<Display> query) =>
        query.Include(d => d.Pages).ThenInclude(p => p.Panels).AsSplitQuery();

    private async Task<Display> Load(Guid id, bool tracking, CancellationToken ct)
    {
        var query = WithChildren(tracking ? db.Displays : db.Displays.AsNoTracking());
        return await query.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new DisplayException(404, DisplayErrorCodes.NotFound);
    }

    private static DisplayDraftDTO Normalize(DisplayDraftDTO draft) =>
        DisplayRules.Normalize(draft, out var errors) ?? throw new DisplayValidationException(errors);

    private static List<DisplayAssetUse> Uses(DisplayDraftDTO draft, Guid displayId) =>
        DisplayRules.AssetIds(draft).Select(asset => new DisplayAssetUse { DisplayId = displayId, AssetId = asset }).ToList();

    private async Task RequireAssets(DisplayDraftDTO draft, CancellationToken ct)
    {
        var ids = DisplayRules.AssetIds(draft);
        if (ids.Count == 0) return;
        var known = (await db.Assets.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        var errors = DisplayRules.AssetPaths(draft).Where(p => !known.Contains(p.AssetId))
            .ToDictionary(p => p.Path, _ => new[] { DisplayRules.NotFound }, StringComparer.Ordinal);
        if (errors.Count > 0) throw new DisplayValidationException(errors);
    }

    private async Task RequireFacility(Guid facilityId, CancellationToken ct)
    {
        EntityReference? facility;
        try
        {
            facility = await references.GetAsync("facilities", "facilities", facilityId, ct);
        }
        catch (ReferenceUnavailableException)
        {
            throw new DisplayException(503, DisplayErrorCodes.DependencyUnavailable);
        }
        if (facility is null)
            throw new DisplayValidationException(new Dictionary<string, string[]> { ["facilityId"] = [DisplayRules.NotFound] });
    }

    private async Task RequireFreeSlug(string slug, Guid? id, CancellationToken ct)
    {
        if (await db.Displays.AnyAsync(d => d.Slug == slug && d.Id != id, ct)) throw SlugTaken();
    }

    private static DisplayValidationException SlugTaken() =>
        new(new Dictionary<string, string[]> { ["slug"] = [DisplayRules.Taken] });

    private async Task Save(string slug, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DisplayException(409, DisplayErrorCodes.VersionConflict);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: DisplaysDbContext.SlugIndex })
        {
            throw SlugTaken();
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // An asset referenced by the draft was deleted after validation.
            throw new DisplayValidationException(new Dictionary<string, string[]> { ["assets"] = [DisplayRules.NotFound] });
        }
    }
}
