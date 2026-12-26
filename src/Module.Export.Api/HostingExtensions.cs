using Microsoft.AspNetCore.Authentication.JwtBearer;
using VeloTime.Module.Common;

namespace VeloTime.Module.Export.Api;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddExportApi(this IHostApplicationBuilder builder)
    {
        // Signed-in riders only; Export has no admin routes.
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o => o.UseModuleConventions(problemCode: true));
        return builder;
    }
}
