using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using VeloTime.Module.Notifications.Interface;

namespace VeloTime.Module.Notifications.Api;

public static class HostingExtensions
{
    public static IHostApplicationBuilder AddNotificationsApi(this IHostApplicationBuilder builder)
    {
        builder.AddModuleAuthentication();
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o => o.MapInboundClaims = false);
        builder.Services.AddAuthorizationBuilder().AddPolicy(NotificationAuthorization.AdministrationPolicy,
            p => p.RequireAuthenticatedUser().RequireClaim(NotificationAuthorization.PermissionClaimType,
                NotificationAuthorization.GlobalAdministrationPermission));
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi(o =>
        {
            o.AddSchemaTransformer((schema, context, ct) =>
            {
                // Enums travel as their JsonStringEnumMemberName codes.
                if (context.JsonTypeInfo.Type.IsEnum)
                {
                    schema.Type = JsonSchemaType.String;
                    schema.Enum = Enum.GetNames(context.JsonTypeInfo.Type).Select(name =>
                        (JsonNode)JsonValue.Create(context.JsonTypeInfo.Type.GetField(name)!
                            .GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name)!).ToList();
                }
                if (context.JsonTypeInfo.Type == typeof(ProblemDetails) || context.JsonTypeInfo.Type == typeof(HttpValidationProblemDetails))
                {
                    schema.AdditionalPropertiesAllowed = true;
                    schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
                    schema.Properties["code"] = new OpenApiSchema { Type = JsonSchemaType.String };
                }
                if (context.JsonTypeInfo.Type == typeof(Interface.Data.CreateNotificationRequest) ||
                    context.JsonTypeInfo.Type == typeof(Interface.Data.UpdateNotificationRequest))
                    schema.Required?.Remove("endsAtUtc");
                return Task.CompletedTask;
            });
            o.AddOperationTransformer((operation, context, ct) =>
            {
                if (context.Description.RelativePath != "api/notifications/active")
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
