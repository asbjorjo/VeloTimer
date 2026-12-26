using VeloTime.Module.Common;

namespace VeloTime.Module.Statistics.Api;

public static class StatisticsOpenApi
{
    public const string DocumentPath = "/api/statistics/openapi/v1.json";
    public const string SwaggerUiPrefix = "api/statistics/swagger";

    public static IServiceCollection AddStatisticsOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(o => o.UseModuleConventions(
            "A Keycloak access token, or a personal access token (vt_pat_...) on the RiderLive endpoints."));

    public static WebApplication MapStatisticsApiDocs(this WebApplication app)
    {
        app.MapOpenApi(DocumentPath).AllowAnonymous();
        app.UseSwaggerUI(options =>
        {
            options.RoutePrefix = SwaggerUiPrefix;
            options.SwaggerEndpoint(DocumentPath, "VeloTime Statistics API V1");
        });
        return app;
    }
}
