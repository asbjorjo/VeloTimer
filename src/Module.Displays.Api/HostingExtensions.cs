using Microsoft.AspNetCore.Authentication.JwtBearer;
using VeloTime.Module.Common;

namespace VeloTime.Module.Displays.Api;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddDisplaysApi(this IHostApplicationBuilder builder)
    {
        // Registers the Displays.Admin and Administration.References policies (Module.Common AdministrationAuthorization).
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o => o.UseModuleConventions(problemCode: true));
        return builder;
    }
}
