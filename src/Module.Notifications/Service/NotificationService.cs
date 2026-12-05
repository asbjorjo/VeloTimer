using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VeloTime.Module.Common;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Notifications.Mapping;
using VeloTime.Module.Notifications.Model;
using VeloTime.Module.Notifications.Storage;

namespace VeloTime.Module.Notifications.Service;

/// <param name="references">Checks that a notice's facility exists; without it (tests) every facility is accepted.</param>
public sealed class NotificationService(NotificationsDbContext db, TimeProvider clock, ILogger<NotificationService> logger,
    IAdministrationReferences? references = null)
{
    /// <summary>
    /// Notices the reader may see that are active now or start within the lookahead, hidden ones included: global
    /// notices plus notices about <paramref name="facilityIds"/> (at most <see cref="NotificationLimits.MaximumFacilities"/>).
    /// </summary>
    public async Task<ActiveNotificationsDTO> ActiveAsync(NotificationReader? reader, CancellationToken ct = default,
        IReadOnlyCollection<Guid>? facilityIds = null)
    {
        var now = clock.GetUtcNow();
        var horizon = now.AddSeconds(NotificationLimits.LookaheadSeconds);
        var facilities = (facilityIds ?? []).Where(id => id != Guid.Empty).Distinct().Take(NotificationLimits.MaximumFacilities).ToArray();
        var candidates = await Visible(reader)
            .Where(n => n.FacilityId == null || facilities.Contains(n.FacilityId.Value))
            .Where(n => n.StartsAtUtc <= horizon && (n.EndsAtUtc == null || (n.EndsAtUtc > now && n.EndsAtUtc > n.StartsAtUtc)))
            .OrderByDescending(n => n.Severity == NotificationSeverity.Error ? 3 : n.Severity == NotificationSeverity.Warning ? 2 : 1)
            .ThenByDescending(n => n.StartsAtUtc)
            .ThenBy(n => n.Id)
            .Take(NotificationLimits.MaximumActive * 4 + 1)
            .AsNoTracking()
            .ToListAsync(ct);
        // A facility notice addressed to a role reaches holders of that role at that facility only.
        var notices = candidates.Where(n => n.FacilityId is not { } facility || n.AudienceKind != NotificationAudienceKind.Role
            || reader?.HoldsOn(n.AudienceRole!, facility) == true).Take(NotificationLimits.MaximumActive + 1).ToList();
        if (notices.Count > NotificationLimits.MaximumActive)
        {
            logger.LogWarning("More than {Maximum} active notifications; the list was truncated.", NotificationLimits.MaximumActive);
            notices.RemoveAt(notices.Count - 1);
        }

        var hides = new Dictionary<Guid, NotificationHide>();
        if (reader is not null && notices.Count > 0)
        {
            var ids = notices.Select(n => n.Id).ToArray();
            hides = await db.Hides.AsNoTracking()
                .Where(h => h.Issuer == reader.Issuer && h.Subject == reader.Subject && ids.Contains(h.NotificationId)
                    && (h.HiddenUntilUtc == null || h.HiddenUntilUtc > now))
                .ToDictionaryAsync(h => h.NotificationId, ct);
        }

        var items = notices.Select(n => n.ToReaderDto(hides.GetValueOrDefault(n.Id))).ToArray();
        var changes = items.SelectMany(n => new[] { n.StartsAtUtc, n.EndsAtUtc, n.Hide?.HiddenUntilUtc })
            .Where(t => t > now).Select(t => t!.Value).ToArray();
        return new(now, changes.Length == 0 ? null : changes.Min(), items);
    }

    /// <summary>Idempotent. Hiding a notice that has ended, vanished or is not visible to the reader is a no-op.</summary>
    public async Task HideAsync(Guid id, NotificationReader reader, NotificationHideOption option, CancellationToken ct = default)
    {
        if (!NotificationHideOptions.IsStoredByApi(option))
            throw new NotificationException(400, NotificationErrorCodes.HideOptionNotAllowed);
        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        var notice = await Visible(reader).AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, ct);
        if (notice is null || notice.EndsAtUtc <= now) return;
        if (!NotificationHideOptions.For(notice.Severity).Contains(option))
            throw new NotificationException(400, NotificationErrorCodes.HideOptionNotAllowed);

        var until = option == NotificationHideOption.Day ? now.AddSeconds(NotificationLimits.HideForDaySeconds) : (DateTimeOffset?)null;
        var hide = await db.Hides.SingleOrDefaultAsync(h => h.Issuer == reader.Issuer && h.Subject == reader.Subject && h.NotificationId == id, ct);
        if (hide is null)
        {
            db.Hides.Add(new() { Issuer = reader.Issuer, Subject = reader.Subject, NotificationId = id, Option = option, HiddenAtUtc = now, HiddenUntilUtc = until });
        }
        else
        {
            hide.Option = option;
            hide.HiddenAtUtc = now;
            hide.HiddenUntilUtc = until;
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (hide is null)
        {
            // A concurrent hide of the same notice by the same reader won the insert; the outcome is the same.
        }
    }

    /// <summary>Show again. Idempotent.</summary>
    public Task UnhideAsync(Guid id, NotificationReader reader, CancellationToken ct = default) =>
        db.Hides.Where(h => h.Issuer == reader.Issuer && h.Subject == reader.Subject && h.NotificationId == id)
            .ExecuteDeleteAsync(ct);

    /// <summary>The notices the caller manages: all for platform admins, else their facilities' notices.</summary>
    public async Task<IReadOnlyList<NotificationAdministrationDTO>> ListAsync(CancellationToken ct = default, NotificationAccess? access = null)
    {
        var query = db.Notifications.AsNoTracking();
        if ((access ?? NotificationAccess.Platform).Facilities is { } granted)
            query = query.Where(n => n.FacilityId != null && granted.Contains(n.FacilityId.Value));
        return (await query.OrderByDescending(n => n.StartsAtUtc).ThenBy(n => n.Id).ToListAsync(ct))
            .Select(n => n.ToAdministrationDto()).ToArray();
    }

    public async Task<NotificationAdministrationDTO> GetAsync(Guid id, CancellationToken ct = default, NotificationAccess? access = null)
    {
        var notice = await Find(id, ct);
        (access ?? NotificationAccess.Platform).Require(notice.FacilityId);
        return notice.ToAdministrationDto();
    }

    public async Task<NotificationAdministrationDTO> CreateAsync(CreateNotificationRequest request, CancellationToken ct = default,
        NotificationAccess? access = null)
    {
        (access ?? NotificationAccess.Platform).Require(request.FacilityId, request.Audience?.Kind);
        Validate(request.Content, request.Severity, request.Audience!, request.StartsAtUtc, request.EndsAtUtc, request.FacilityId);
        await RequireFacility(request.FacilityId, ct);
        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        var notice = new Notification
        {
            Id = Guid.CreateVersion7(), EnglishTitle = "", EnglishBody = "", NorwegianBokmalTitle = "", NorwegianBokmalBody = "",
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        notice.Apply(request.Content, request.Severity, request.Audience!, request.StartsAtUtc, request.EndsAtUtc, request.FacilityId);
        db.Notifications.Add(notice);
        await db.SaveChangesAsync(ct);
        return notice.ToAdministrationDto();
    }

    /// <summary>
    /// Creates a notice for one user with the caller's id. Idempotent: when the id exists for the same recipient nothing
    /// changes; an id taken by another recipient is a conflict. Returns true when the notice was created.
    /// </summary>
    public async Task<bool> SendToUserAsync(Guid id, string issuer, SendUserNotificationRequest request, CancellationToken ct = default)
    {
        if (id == Guid.Empty) throw new NotificationValidationException(new Dictionary<string, string[]> { ["id"] = [NotificationRules.Required] });
        var audience = new NotificationAudienceDTO(NotificationAudienceKind.User, RecipientIssuer: issuer, RecipientSubject: request.RecipientSubject);
        Validate(request.Content, request.Severity, audience, request.StartsAtUtc, request.EndsAtUtc);
        var existing = await db.Notifications.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, ct);
        if (existing is not null) return SameRecipient(existing, audience) ? false : throw new NotificationException(409, NotificationErrorCodes.VersionConflict);

        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        var notice = new Notification
        {
            Id = id, EnglishTitle = "", EnglishBody = "", NorwegianBokmalTitle = "", NorwegianBokmalBody = "",
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        notice.Apply(request.Content, request.Severity, audience, request.StartsAtUtc, request.EndsAtUtc, facilityId: null);
        db.Notifications.Add(notice);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // A concurrent send of the same id won the insert.
            db.ChangeTracker.Clear();
            existing = await db.Notifications.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, ct);
            if (existing is not null && SameRecipient(existing, audience)) return false;
            throw;
        }
    }

    private static bool SameRecipient(Notification notice, NotificationAudienceDTO audience) =>
        notice.AudienceKind == NotificationAudienceKind.User && notice.RecipientIssuer == audience.RecipientIssuer
        && notice.RecipientSubject == audience.RecipientSubject;

    /// <summary>Needs the caller to manage the notice's current facility and, when it moves, the new one.</summary>
    public async Task<NotificationAdministrationDTO> UpdateAsync(Guid id, UpdateNotificationRequest request, CancellationToken ct = default,
        NotificationAccess? access = null)
    {
        access ??= NotificationAccess.Platform;
        access.Require(request.FacilityId, request.Audience?.Kind);
        Validate(request.Content, request.Severity, request.Audience!, request.StartsAtUtc, request.EndsAtUtc, request.FacilityId);
        var notice = await Find(id, ct);
        access.Require(notice.FacilityId, notice.AudienceKind);
        ExpectVersion(notice, request.ExpectedVersion);
        if (request.FacilityId != notice.FacilityId) await RequireFacility(request.FacilityId, ct);
        notice.Apply(request.Content, request.Severity, request.Audience!, request.StartsAtUtc, request.EndsAtUtc, request.FacilityId);
        notice.Version++;
        notice.UpdatedAtUtc = NotificationMapper.Microseconds(clock.GetUtcNow());
        await Save(ct);
        return notice.ToAdministrationDto();
    }

    public async Task<NotificationAdministrationDTO> EndAsync(Guid id, EndNotificationRequest request, CancellationToken ct = default,
        NotificationAccess? access = null)
    {
        var notice = await Find(id, ct);
        (access ?? NotificationAccess.Platform).Require(notice.FacilityId);
        ExpectVersion(notice, request.ExpectedVersion);
        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        if (notice.EndsAtUtc is null || notice.EndsAtUtc > now)
        {
            notice.EndsAtUtc = now;
            notice.UpdatedAtUtc = now;
            notice.Version++;
            await Save(ct);
        }
        return notice.ToAdministrationDto();
    }

    /// <summary>Notices about a facility that have not ended, for the Facilities deletion check. Ended ones do not block it.</summary>
    public async Task<DependencySummary> FacilityDependenciesAsync(Guid facilityId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var titles = await db.Notifications.AsNoTracking()
            .Where(n => n.FacilityId == facilityId && (n.EndsAtUtc == null || (n.EndsAtUtc > now && n.EndsAtUtc > n.StartsAtUtc)))
            .OrderBy(n => n.StartsAtUtc).Select(n => n.EnglishTitle).ToListAsync(ct);
        return new(titles.Count, titles.Count == 0
            ? "This facility has no current or upcoming notices."
            : $"This facility has {titles.Count} current or upcoming notice(s): {string.Join(", ", titles)}. End them first.");
    }

    private async Task RequireFacility(Guid? facilityId, CancellationToken ct)
    {
        if (facilityId is not { } id || references is null) return;
        EntityReference? facility;
        try { facility = await references.GetAsync("facilities", "facilities", id, ct); }
        catch (ReferenceUnavailableException) { throw new NotificationException(503, NotificationErrorCodes.DependencyUnavailable); }
        if (facility is null)
            throw new NotificationValidationException(new Dictionary<string, string[]> { ["facilityId"] = [NotificationRules.NotFound] });
    }

    private IQueryable<Notification> Visible(NotificationReader? reader)
    {
        if (reader is null) return db.Notifications.Where(n => n.AudienceKind == NotificationAudienceKind.Everyone);
        var roles = reader.Roles.ToArray();
        return db.Notifications.Where(n => n.AudienceKind == NotificationAudienceKind.Everyone
            || n.AudienceKind == NotificationAudienceKind.Authenticated
            || (n.AudienceKind == NotificationAudienceKind.Role && roles.Contains(n.AudienceRole!))
            || (n.AudienceKind == NotificationAudienceKind.User && n.RecipientIssuer == reader.Issuer && n.RecipientSubject == reader.Subject));
    }

    private async Task<Notification> Find(Guid id, CancellationToken ct) =>
        await db.Notifications.SingleOrDefaultAsync(n => n.Id == id, ct)
            ?? throw new NotificationException(404, NotificationErrorCodes.NotFound);

    private static void ExpectVersion(Notification notice, long expected)
    {
        if (notice.Version != expected) throw new NotificationException(409, NotificationErrorCodes.VersionConflict);
    }

    private async Task Save(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new NotificationException(409, NotificationErrorCodes.VersionConflict);
        }
    }

    private static void Validate(NotificationContentDTO content, NotificationSeverity severity, NotificationAudienceDTO audience,
        DateTimeOffset start, DateTimeOffset? end, Guid? facilityId = null)
    {
        var errors = NotificationRules.Validate(content, severity, audience, start, end, facilityId);
        if (errors.Count > 0) throw new NotificationValidationException(errors);
    }
}
