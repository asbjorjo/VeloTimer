using Microsoft.AspNetCore.Authentication.JwtBearer;
using VeloTime.Module.Common;

namespace VeloTime.Module.Conditions.Api;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddConditionsApi(this IHostApplicationBuilder builder)
    {
        // Every route is anonymous today; authentication is there for the shared defaults and later admin routes.
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o => o.UseModuleConventions(problemCode: true));
        return builder;
    }
}
