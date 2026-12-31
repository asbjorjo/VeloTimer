using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using System.Net;
using Microsoft.Extensions.Http.Resilience;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud.Notifications;

public static class NotificationHostingExtensions
{
    public static void AddWebUiNotifications(this WebApplicationBuilder builder)
    {
        builder.Services.AddNotificationsClient().TakeTooManyRequestsAsAnswer().AddDefaultAccessTokenResiliency()
            .AddSignedInUserAccessTokenHandler();
        // Anonymous reads (and the fallback after a rejected token) carry no Authorization header.
        builder.Services.AddHttpClient(NotificationListReader.AnonymousClientName,
            static client => client.BaseAddress = new("https+http://module-notifications-api"));
        if (!builder.Services.Any(service => service.ServiceType == typeof(TimeProvider))) builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<NotificationListReader>();
        builder.Services.AddScoped<RecentFacilities>();
        builder.Services.AddScoped<INotificationsService, ServerNotificationsService>();
        builder.Services.AddScoped<IBugReportService, ServerBugReportService>();
        builder.Services.AddScoped<NotificationsState>();
    }

    /// <summary>
    /// The standard resilience handler, except that 429 is not tried again: it means too many bug reports today, and
    /// waiting a few seconds never helps.
    /// </summary>
    internal static IHttpClientBuilder TakeTooManyRequestsAsAnswer(this IHttpClientBuilder client)
    {
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is experimental, but the only way to replace the default handler of one client.
        client.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        client.AddStandardResilienceHandler(options => options.Retry.ShouldHandle = attempt => ValueTask.FromResult(
            attempt.Outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests && HttpClientResiliencePredicates.IsTransient(attempt.Outcome)));
        return client;
    }
}
