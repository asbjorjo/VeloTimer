using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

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
        services.AddOpenApi(o =>
        {
            // Endpoints that need a caller take a Keycloak bearer token; Swagger UI's Authorize button fills it in.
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
                    Description = "A Keycloak access token. The facility, layout and course point reads need none."
                };
                // TLS ends at the gateway, so the request the API sees is plain http. Leave servers out and Swagger
                // UI calls the origin it was loaded from.
                document.Servers = [];
                return Task.CompletedTask;
            });
        });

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
