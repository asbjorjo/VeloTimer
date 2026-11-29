using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using VeloTime.Module.Displays.Interface;

namespace VeloTime.Module.Displays.Api;

public static class HostingExtensions
{
    private static List<JsonNode> Codes(Type enumType) => Enum.GetNames(enumType).Select(name =>
        (JsonNode)JsonValue.Create(enumType.GetField(name)!.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name)!).ToList();

    public static IHostApplicationBuilder AddDisplaysApi(this IHostApplicationBuilder builder)
    {
        // Registers the Displays.Admin and Administration.References policies (Module.Common AdministrationAuthorization).
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o =>
        {
            o.AddSchemaTransformer((schema, context, ct) =>
            {
                // Enums travel as their JsonStringEnumMemberName codes, also when nullable or in a list.
                var type = context.JsonTypeInfo.Type;
                if (type.IsEnum)
                {
                    schema.Type = JsonSchemaType.String;
                    schema.Enum = Codes(type);
                }
                else if (Nullable.GetUnderlyingType(type) is { IsEnum: true } nullableEnum)
                {
                    schema.Type = JsonSchemaType.String | JsonSchemaType.Null;
                    schema.Enum = [.. Codes(nullableEnum), null!];
                }
                else if (type.IsGenericType && type.GetGenericArguments() is [{ IsEnum: true } element] &&
                         typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
                {
                    schema.Items = new OpenApiSchema { Type = JsonSchemaType.String, Enum = Codes(element) };
                }
                if (context.JsonTypeInfo.Type == typeof(ProblemDetails) || context.JsonTypeInfo.Type == typeof(HttpValidationProblemDetails))
                {
                    schema.AdditionalPropertiesAllowed = true;
                    schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
                    schema.Properties["code"] = new OpenApiSchema { Type = JsonSchemaType.String };
                }
                return Task.CompletedTask;
            });
            o.AddOperationTransformer((operation, context, ct) =>
            {
                if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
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
                    { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" };
                return Task.CompletedTask;
            });
        });
        return builder;
    }
}
