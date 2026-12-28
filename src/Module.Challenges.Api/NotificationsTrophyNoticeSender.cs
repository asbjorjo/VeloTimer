using VeloTime.Module.Challenges.Service;
using VeloTime.Module.Notifications.Client;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.Module.Challenges.Api;

/// <summary>Sends trophy notices through the Notifications API with the Challenges service account (<c>notifications.send</c>).</summary>
internal sealed class NotificationsTrophyNoticeSender(INotificationsClient notifications) : ITrophyNoticeSender
{
    public Task SendAsync(TrophyNotice notice, CancellationToken cancellationToken)
    {
        var starts = new DateTimeOffset(DateTime.SpecifyKind(notice.AwardedAtUtc, DateTimeKind.Utc));
        return notifications.SendUserNotificationAsync(notice.Id, new SendUserNotificationRequest(notice.UserId.ToString("D"),
            new NotificationContentDTO(new(notice.English.Title, notice.English.Body), new(notice.Norwegian.Title, notice.Norwegian.Body)),
            NotificationSeverity.Info, starts, starts + TrophyNotices.Duration), cancellationToken);
    }
}
