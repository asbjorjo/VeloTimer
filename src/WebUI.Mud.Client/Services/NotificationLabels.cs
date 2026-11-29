using System.Globalization;
using Microsoft.Extensions.Localization;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

public static class NotificationLabels
{
    public static NotificationTextDTO Text(NotificationContentDTO content) =>
        CultureInfo.CurrentUICulture.Name == "nb-NO" ? content.NorwegianBokmal : content.English;

    public static string Option(NotificationHideOption option, IStringLocalizer<SharedResource> strings, CultureInfo culture) => option switch
    {
        NotificationHideOption.Good => strings["NotificationsHidePermanent"],
        NotificationHideOption.Day => strings["NotificationsHideDuration",
            strings["NotificationsDays", (NotificationLimits.HideForDaySeconds / 86400).ToString("N0", culture)]],
        _ => strings["NotificationsHideTab"]
    };
}
