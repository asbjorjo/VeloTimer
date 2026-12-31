using Microsoft.EntityFrameworkCore;
using Npgsql;
using VeloTime.Module.Access.Interface;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Notifications.Mapping;
using VeloTime.Module.Notifications.Model;
using VeloTime.Module.Notifications.Storage;

namespace VeloTime.Module.Notifications.Service;

/// <summary>Bug reports from users, read by platform admins (docs/guides/webui.md "Features in testing").</summary>
public sealed class BugReportService(NotificationsDbContext db, TimeProvider clock)
{
    /// <summary>The Access role that hears about new reports.</summary>
    private const string AdministratorRole = AccessRoles.PlatformAdmin;

    private const int MaximumAttempts = 3;

    /// <summary>Stores the report and, with it, a notice to platform admins. Idempotent per id, so a retried send is stored once.</summary>
    public async Task CreateAsync(string issuer, string subject, string? name, CreateBugReportRequest request, CancellationToken ct = default)
    {
        var errors = BugReportRules.Validate(request);
        if (errors.Count > 0) throw new NotificationValidationException(errors);

        if (await IsStored(request.Id, issuer, subject, ct)) return;

        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        var since = now.AddSeconds(-BugReportLimits.WindowSeconds);
        if (await db.BugReports.CountAsync(r => r.ReporterIssuer == issuer && r.ReporterSubject == subject && r.CreatedAtUtc > since, ct)
            >= BugReportLimits.MaximumPerUser)
            throw new NotificationException(429, NotificationErrorCodes.TooManyBugReports);

        var report = new BugReport
        {
            Id = request.Id, CreatedAtUtc = now, ReporterIssuer = issuer, ReporterSubject = subject,
            ReporterName = name?.Length > BugReportLimits.MaximumReporterNameLength ? name[..BugReportLimits.MaximumReporterNameLength] : name,
            Feature = request.Feature.Trim(), Page = request.Page, Version = request.Version, Language = request.Language,
            Browser = Text(request.Browser), WhatHappened = request.WhatHappened.Trim(), Steps = Text(request.Steps)
        };
        db.BugReports.Add(report);
        db.Notifications.Add(new()
        {
            Id = report.Id, Severity = NotificationSeverity.Info,
            EnglishTitle = $"New bug report: {report.Feature}", EnglishBody = "Read it under Admin, Bug reports.",
            NorwegianBokmalTitle = $"Ny feilmelding: {report.Feature}", NorwegianBokmalBody = "Les den under Admin, Feilmeldinger.",
            AudienceKind = NotificationAudienceKind.Role, AudienceRole = AdministratorRole,
            StartsAtUtc = now, EndsAtUtc = now.AddSeconds(BugReportLimits.NoticeSeconds), CreatedAtUtc = now, UpdatedAtUtc = now
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A retry can overtake the first attempt. Without a report of theirs, the id belongs to another notice.
            if (!await IsStored(request.Id, issuer, subject, ct)) throw new NotificationException(409, NotificationErrorCodes.VersionConflict);
        }
    }

    /// <summary>Whether the user has already sent this report; 409 when the id is someone else's.</summary>
    private async Task<bool> IsStored(Guid id, string issuer, string subject, CancellationToken ct)
    {
        var reporter = await db.BugReports.AsNoTracking().Where(r => r.Id == id)
            .Select(r => new { r.ReporterIssuer, r.ReporterSubject }).SingleOrDefaultAsync(ct);
        if (reporter is null) return false;
        return reporter.ReporterIssuer == issuer && reporter.ReporterSubject == subject
            ? true
            : throw new NotificationException(409, NotificationErrorCodes.VersionConflict);
    }

    /// <summary>The newest reports that are handled, or that still wait.</summary>
    public async Task<IReadOnlyList<BugReportDTO>> ListAsync(bool handled, CancellationToken ct = default) =>
        await db.BugReports.AsNoTracking().Where(r => r.HandledAtUtc != null == handled)
            .OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.Id).Take(BugReportLimits.MaximumListed)
            .Select(r => new BugReportDTO(r.Id, r.CreatedAtUtc, r.ReporterName, r.Feature, r.Page, r.Version, r.Language, r.Browser,
                r.WhatHappened, r.Steps, r.HandledAtUtc))
            .ToListAsync(ct);

    /// <summary>Marks a report as handled, which also ends its notice, or puts it back. Idempotent.</summary>
    public Task SetHandledAsync(Guid id, bool handled, CancellationToken ct = default) => Save(async () =>
    {
        var report = await db.BugReports.SingleOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new NotificationException(404, NotificationErrorCodes.NotFound);
        if (report.HandledAtUtc is not null == handled) return;
        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        report.HandledAtUtc = handled ? now : null;
        if (handled) await EndNotice(id, now, ct);
    }, ct);

    /// <summary>Deletes the report and ends its notice. Idempotent.</summary>
    public Task DeleteAsync(Guid id, CancellationToken ct = default) => Save(async () =>
    {
        if (await db.BugReports.SingleOrDefaultAsync(r => r.Id == id, ct) is not { } report) return;
        db.BugReports.Remove(report);
        await EndNotice(id, NotificationMapper.Microseconds(clock.GetUtcNow()), ct);
    }, ct);

    /// <summary>
    /// Applies the change and saves it. Another administrator can change the report or its notice at the same time; the
    /// change is then applied again to what they left.
    /// </summary>
    private async Task Save(Func<Task> change, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await change();
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                if (attempt == MaximumAttempts) throw new NotificationException(409, NotificationErrorCodes.VersionConflict);
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task EndNotice(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Notifications.SingleOrDefaultAsync(n => n.Id == id && n.EndsAtUtc > now, ct) is not { } notice) return;
        (notice.EndsAtUtc, notice.UpdatedAtUtc) = (now, now);
        notice.Version++;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
