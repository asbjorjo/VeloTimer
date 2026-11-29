using VeloTime.Module.Notifications.Interface;

namespace VeloTime.Module.Notifications.Model;

/// <summary>One signed-in reader's hide of one notice. Null HiddenUntilUtc hides it until the notice ends.</summary>
public sealed class NotificationHide
{
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
    public Guid NotificationId { get; set; }
    public NotificationHideOption Option { get; set; }
    public DateTimeOffset HiddenAtUtc { get; set; }
    public DateTimeOffset? HiddenUntilUtc { get; set; }
}
