using Microsoft.Extensions.DependencyInjection;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>Registers the layout's notification bell and banner with no active notices.</summary>
internal static class EmptyNotifications
{
    internal static NotificationsRenderingTests.FakeNotices Add(IServiceCollection services)
    {
        var notices = new NotificationsRenderingTests.FakeNotices();
        services.AddSingleton<INotificationsService>(notices);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<NotificationsState>();
        return notices;
    }
}
