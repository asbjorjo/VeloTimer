using VeloTime.Module.Common;

namespace VeloTime.Module.Facilities.Api;

/// <summary>
/// API docs for app developers (docs/app-developer-guide.md). They live under /api/facilities so the gateway route
/// that serves the app-facing reads on the API host also serves them.
/// </summary>
public static class FacilitiesOpenApi
{
    public const string DocumentPath = "/api/facilities/openapi/v1.json";
    public const string SwaggerUiPrefix = "api/facilities/swagger";

    public static IServiceCollection AddFacilitiesOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(o => o.UseModuleConventions(
            "A Keycloak access token. The facility, layout and course point reads need none."));

    public static WebApplication MapFacilitiesApiDocs(this WebApplication app)
    {
        app.MapOpenApi(DocumentPath).AllowAnonymous();
        app.UseSwaggerUI(options =>
        {
            options.RoutePrefix = SwaggerUiPrefix;
            options.SwaggerEndpoint(DocumentPath, "VeloTime Facilities API V1");
        });
        return app;
    }
}
