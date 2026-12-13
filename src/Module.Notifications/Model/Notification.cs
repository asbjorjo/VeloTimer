using VeloTime.Module.Notifications.Interface;

namespace VeloTime.Module.Notifications.Model;

/// <summary>Admin-authored notice. Hides stay attached to the id when the text is edited.</summary>
public sealed class Notification
{
    public Guid Id { get; set; }
    public long Version { get; set; } = 1;

    public required string EnglishTitle { get; set; }
    public required string EnglishBody { get; set; }
    public required string NorwegianBokmalTitle { get; set; }
    public required string NorwegianBokmalBody { get; set; }
    public NotificationSeverity Severity { get; set; }

    /// <summary>The facility the notice is about; null for a global notice. Facility admins manage their facilities' notices.</summary>
    public Guid? FacilityId { get; set; }

    public NotificationAudienceKind AudienceKind { get; set; }
    public string? AudienceRole { get; set; }
    public string? RecipientIssuer { get; set; }
    public string? RecipientSubject { get; set; }

    public DateTimeOffset StartsAtUtc { get; set; }
    /// <summary>Exclusive end in UTC; null means open-ended. An end at or before the start is a cancelled notice.</summary>
    public DateTimeOffset? EndsAtUtc { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public List<NotificationHide> Hides { get; set; } = [];
}
