using Microsoft.EntityFrameworkCore;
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

    /// <summary>Stores the report and, with it, a notice to platform admins.</summary>
    public async Task<Guid> CreateAsync(string issuer, string subject, string? name, CreateBugReportRequest request, CancellationToken ct = default)
    {
        var errors = BugReportRules.Validate(request);
        if (errors.Count > 0) throw new NotificationValidationException(errors);

        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        var since = now.AddSeconds(-BugReportLimits.WindowSeconds);
        if (await db.BugReports.CountAsync(r => r.ReporterIssuer == issuer && r.ReporterSubject == subject && r.CreatedAtUtc > since, ct)
            >= BugReportLimits.MaximumPerUser)
            throw new NotificationException(429, NotificationErrorCodes.TooManyBugReports);

        var report = new BugReport
        {
            Id = Guid.CreateVersion7(), CreatedAtUtc = now, ReporterIssuer = issuer, ReporterSubject = subject,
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
        await db.SaveChangesAsync(ct);
        return report.Id;
    }

    /// <summary>The newest reports that are handled, or that still wait.</summary>
    public async Task<IReadOnlyList<BugReportDTO>> ListAsync(bool handled, CancellationToken ct = default) =>
        await db.BugReports.AsNoTracking().Where(r => r.HandledAtUtc != null == handled)
            .OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.Id).Take(BugReportLimits.MaximumListed)
            .Select(r => new BugReportDTO(r.Id, r.CreatedAtUtc, r.ReporterName, r.Feature, r.Page, r.Version, r.Language, r.Browser,
                r.WhatHappened, r.Steps, r.HandledAtUtc))
            .ToListAsync(ct);

    /// <summary>Marks a report as handled, which also ends its notice, or puts it back. Idempotent.</summary>
    public async Task SetHandledAsync(Guid id, bool handled, CancellationToken ct = default)
    {
        var report = await db.BugReports.SingleOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new NotificationException(404, NotificationErrorCodes.NotFound);
        if (report.HandledAtUtc is not null == handled) return;
        var now = NotificationMapper.Microseconds(clock.GetUtcNow());
        report.HandledAtUtc = handled ? now : null;
        if (handled) await EndNotice(id, now, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Deletes the report and ends its notice. Idempotent.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        if (await db.BugReports.SingleOrDefaultAsync(r => r.Id == id, ct) is not { } report) return;
        db.BugReports.Remove(report);
        await EndNotice(id, NotificationMapper.Microseconds(clock.GetUtcNow()), ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task EndNotice(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Notifications.SingleOrDefaultAsync(n => n.Id == id && n.EndsAtUtc > now, ct) is not { } notice) return;
        (notice.EndsAtUtc, notice.UpdatedAtUtc) = (now, now);
        notice.Version++;
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
