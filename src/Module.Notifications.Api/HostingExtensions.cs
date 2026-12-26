using Microsoft.AspNetCore.Authentication.JwtBearer;
using VeloTime.Module.Common;

namespace VeloTime.Module.Notifications.Api;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddNotificationsApi(this IHostApplicationBuilder builder)
    {
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        // Notifications.Admin comes from the shared Access policies (notifications.manage on the platform).
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o => o.UseModuleConventions(problemCode: true)
            .AddSchemaTransformer((schema, context, ct) =>
            {
                if (context.JsonTypeInfo.Type == typeof(Interface.Data.CreateNotificationRequest) ||
                    context.JsonTypeInfo.Type == typeof(Interface.Data.UpdateNotificationRequest) ||
                    context.JsonTypeInfo.Type == typeof(Interface.Data.SendUserNotificationRequest))
                    schema.Required?.Remove("endsAtUtc");
                return Task.CompletedTask;
            }));
        return builder;
    }
}
