using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

namespace VeloTime.Module.Statistics.Api;

public static class StatisticsOpenApi
{
    public const string DocumentPath = "/api/statistics/openapi/v1.json";
    public const string SwaggerUiPrefix = "api/statistics/swagger";

    public static IServiceCollection AddStatisticsOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(o =>
        {
            // Endpoints that need a caller take a bearer token (Keycloak access token or personal access token);
            // Swagger UI's Authorize button fills it in.
            o.AddOperationTransformer((operation, context, ct) =>
            {
                if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any()
                    && context.Description.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any())
                    operation.Security = [new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
                    }];
                return Task.CompletedTask;
            });
            o.AddDocumentTransformer((document, context, ct) =>
            {
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
                    Description = "A Keycloak access token, or a personal access token (vt_pat_...) on the RiderLive endpoints."
                };
                // TLS ends at the gateway, so the request the API sees is plain http. Leave servers out and Swagger
                // UI calls the origin it was loaded from.
                document.Servers = [];
                return Task.CompletedTask;
            });
        });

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
