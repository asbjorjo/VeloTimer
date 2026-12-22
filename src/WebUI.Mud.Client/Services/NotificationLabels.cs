using System.Globalization;
using Microsoft.Extensions.Localization;
using MudBlazor;
using VeloTime.Module.Notifications.Interface;
using VeloTime.Module.Notifications.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components.Ui;

namespace VeloTime.WebUI.Mud.Client.Services;

public static class NotificationLabels
{
    public static NotificationTextDTO Text(NotificationContentDTO content) =>
        CultureInfo.CurrentUICulture.Name == "nb-NO" ? content.NorwegianBokmal : content.English;

    /// <summary>Only an account remembers a hide for good; signed-out hides end with the browser session.</summary>
    public static string Option(NotificationHideOption option, bool signedIn, IStringLocalizer<SharedResource> strings) => option switch
    {
        NotificationHideOption.Good when signedIn => strings["NotificationsHideForGood"],
        NotificationHideOption.Day => strings["NotificationsHideForDay"],
        _ => strings["NotificationsHideForSession"]
    };

    public static string Severity(NotificationSeverity severity, IStringLocalizer<SharedResource> strings) => severity switch
    {
        NotificationSeverity.Error => strings["NotificationsError"],
        NotificationSeverity.Warning => strings["NotificationsWarning"],
        _ => strings["NotificationsInfo"]
    };

    public static StatusTone Tone(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Error => StatusTone.Error,
        NotificationSeverity.Warning => StatusTone.Warning,
        _ => StatusTone.Info
    };

    public static string Icon(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Error => Icons.Material.Filled.Error,
        NotificationSeverity.Warning => Icons.Material.Filled.Warning,
        _ => Icons.Material.Filled.Info
    };
}
