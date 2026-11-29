using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Notifications;

public static class NotificationHostingExtensions
{
    public static void AddWebUiNotifications(this WebApplicationBuilder builder)
    {
        builder.Services.AddNotificationsClient().AddDefaultAccessTokenResiliency()
            .AddUserAccessTokenHandler();
        // Anonymous reads (and the fallback after a rejected token) carry no Authorization header.
        builder.Services.AddHttpClient(NotificationListReader.AnonymousClientName,
            static client => client.BaseAddress = new("https+http://module-notifications-api"));
        if (!builder.Services.Any(service => service.ServiceType == typeof(TimeProvider))) builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<NotificationListReader>();
        builder.Services.AddScoped<INotificationsService, ServerNotificationsService>();
        builder.Services.AddScoped<NotificationsState>();
        builder.Services.AddAuthorization(options => options.AddPolicy("Notifications.Admin", policy =>
            policy.RequireAuthenticatedUser().RequireClaim("velotime_permission", "velotime.admin")));
    }
}
