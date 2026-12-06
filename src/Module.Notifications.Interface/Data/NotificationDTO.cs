namespace VeloTime.Module.Notifications.Interface.Data;

/// <summary>Plain text in one locale; no HTML or template execution.</summary>
public sealed record NotificationTextDTO(string Title, string Body);

public sealed record NotificationContentDTO(NotificationTextDTO English, NotificationTextDTO NorwegianBokmal);

/// <summary>Admin-only targeting. Unused fields must be null.</summary>
public sealed record NotificationAudienceDTO(
    NotificationAudienceKind Kind,
    string? Role = null,
    string? RecipientIssuer = null,
    string? RecipientSubject = null);

/// <summary>The caller's server-stored hide. Null HiddenUntilUtc means hidden until the notice ends.</summary>
public sealed record NotificationHideDTO(NotificationHideOption Option, DateTimeOffset HiddenAtUtc, DateTimeOffset? HiddenUntilUtc);

/// <summary>
/// Reader projection: no audience, recipient or author data. FacilityId is set for a facility notice (null = global).
/// FacilityName is never set by the Notifications API; the WebUI fills it in for its labels.
/// </summary>
public sealed record NotificationDTO(
    Guid Id,
    long Version,
    NotificationContentDTO Content,
    NotificationSeverity Severity,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    NotificationHideDTO? Hide,
    Guid? FacilityId = null,
    string? FacilityName = null);

/// <summary>
/// Every notice the caller may see that is active now or starts within <see cref="NotificationLimits.LookaheadSeconds"/>,
/// hidden ones included (with <see cref="NotificationDTO.Hide"/>). NextChangeAtUtc is the earliest start, end or
/// hide expiry among the items; clients refresh then.
/// </summary>
public sealed record ActiveNotificationsDTO(
    DateTimeOffset ServerNowUtc,
    DateTimeOffset? NextChangeAtUtc,
    IReadOnlyList<NotificationDTO> Items);

public sealed record HideNotificationRequest(NotificationHideOption For);

public sealed record NotificationAdministrationDTO(
    Guid Id,
    long Version,
    NotificationContentDTO Content,
    NotificationSeverity Severity,
    NotificationAudienceDTO Audience,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    Guid? FacilityId = null);

/// <summary>FacilityId null makes a global notice (platform admins only); set, the notice is about that facility.</summary>
public sealed record CreateNotificationRequest(
    NotificationContentDTO Content,
    NotificationSeverity Severity,
    NotificationAudienceDTO Audience,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    Guid? FacilityId = null);

/// <summary>Full replacement with optimistic concurrency, the facility scope included.</summary>
public sealed record UpdateNotificationRequest(
    long ExpectedVersion,
    NotificationContentDTO Content,
    NotificationSeverity Severity,
    NotificationAudienceDTO Audience,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    Guid? FacilityId = null);

/// <summary>End immediately at server UTC now. A notice that has not started is cancelled.</summary>
public sealed record EndNotificationRequest(long ExpectedVersion);

/// <summary>
/// A notice from a service to one user, such as a transponder battery warning. The recipient is the user's id
/// (<c>sub</c>) in the caller's own realm: the API takes the issuer from the caller's token. Sending again with the same
/// id is a no-op, so a caller can retry after a lost response.
/// </summary>
public sealed record SendUserNotificationRequest(
    string RecipientSubject,
    NotificationContentDTO Content,
    NotificationSeverity Severity,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset? EndsAtUtc);
