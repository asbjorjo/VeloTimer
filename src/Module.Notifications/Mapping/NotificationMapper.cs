using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.Module.Notifications.Model;

namespace VeloTime.Module.Notifications.Mapping;

public static class NotificationMapper
{
    public static NotificationContentDTO Content(this Notification n) =>
        new(new(n.EnglishTitle, n.EnglishBody), new(n.NorwegianBokmalTitle, n.NorwegianBokmalBody));

    public static NotificationDTO ToReaderDto(this Notification n, NotificationHide? hide) =>
        new(n.Id, n.Version, n.Content(), n.Severity, n.StartsAtUtc, n.EndsAtUtc,
            hide is null ? null : new(hide.Option, hide.HiddenAtUtc, hide.HiddenUntilUtc), n.FacilityId);

    public static NotificationAdministrationDTO ToAdministrationDto(this Notification n) =>
        new(n.Id, n.Version, n.Content(), n.Severity,
            new(n.AudienceKind, n.AudienceRole, n.RecipientIssuer, n.RecipientSubject),
            n.StartsAtUtc, n.EndsAtUtc, n.CreatedAtUtc, n.UpdatedAtUtc, n.FacilityId);

    public static void Apply(this Notification n, NotificationContentDTO content, NotificationSeverity severity,
        NotificationAudienceDTO audience, DateTimeOffset start, DateTimeOffset? end, Guid? facilityId)
    {
        n.FacilityId = facilityId;
        n.EnglishTitle = content.English.Title;
        n.EnglishBody = content.English.Body;
        n.NorwegianBokmalTitle = content.NorwegianBokmal.Title;
        n.NorwegianBokmalBody = content.NorwegianBokmal.Body;
        n.Severity = severity;
        n.AudienceKind = audience.Kind;
        n.AudienceRole = audience.Role;
        n.RecipientIssuer = audience.RecipientIssuer;
        n.RecipientSubject = audience.RecipientSubject;
        n.StartsAtUtc = Microseconds(start);
        n.EndsAtUtc = end is { } e ? Microseconds(e) : null;
    }

    /// <summary>PostgreSQL timestamptz keeps microseconds; truncate so returned state equals stored state.</summary>
    public static DateTimeOffset Microseconds(DateTimeOffset value) =>
        new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);
}
