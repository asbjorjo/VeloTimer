using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VeloTime.Module.Common;

namespace VeloTime.Module.Access.Api;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddAccessApi(this IHostApplicationBuilder builder)
    {
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        builder.Services.Replace(ServiceDescriptor.Scoped<IAccessSnapshotSource, LocalAccessSnapshotSource>());
        // Personal access tokens reach only the snapshot and the token's own identity (UsePersonalTokenScopes).
        builder.Services.AddPersonalTokenAuthentication<LocalPersonalTokenResolver>();
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o => o.UseModuleConventions(problemCode: true));
        return builder;
    }
}
