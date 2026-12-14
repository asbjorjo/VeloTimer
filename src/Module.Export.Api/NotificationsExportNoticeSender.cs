using VeloTime.Module.Export.Service;
using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.Module.Export.Api;

/// <summary>Sends export notices through the Notifications API with the Export service account (<c>notifications.send</c>).</summary>
public sealed class NotificationsExportNoticeSender(INotificationsClient notifications) : IExportNoticeSender
{
    public Task SendReconnectNeededAsync(Guid noticeId, Guid userId, string provider, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var (english, norwegian) = ExportNotices.ReconnectNeeded(provider);
        var starts = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
        return notifications.SendUserNotificationAsync(noticeId, new SendUserNotificationRequest(
            userId.ToString("D"),
            new NotificationContentDTO(new(english.Title, english.Body), new(norwegian.Title, norwegian.Body)),
            NotificationSeverity.Warning,
            starts,
            starts + ExportNotices.Duration), cancellationToken);
    }
}
