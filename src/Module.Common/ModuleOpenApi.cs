using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace VeloTime.Module.Common;

/// <summary>
/// The conventions every module API follows in the document it describes itself with. The authored specification in
/// <c>api/specs</c> is the contract; this document exists to prove the running host matches it, so it states what the
/// host really does (which routes ask for a token, which values an enum takes) in the plain form a specification uses.
/// </summary>
public static class ModuleOpenApi
{
    private const string Bearer = "Bearer";
    private const string EnumValues = "x-enum-values";

    /// <summary>Applies the shared schema, security and document conventions.</summary>
    /// <param name="options">The options of the API's document.</param>
    /// <param name="bearerDescription">What the bearer token is, for Swagger UI.</param>
    /// <param name="problemCode">Whether problem responses declare the <c>code</c> extension.</param>
    public static OpenApiOptions UseModuleConventions(
        this OpenApiOptions options, string bearerDescription = "A Keycloak access token.", bool problemCode = false)
    {
        options.AddSchemaTransformer((schema, context, _) =>
        {
            var type = context.JsonTypeInfo.Type;
            DescribeNumber(schema);
            DescribeEnum(schema, type, context.JsonTypeInfo.Options);
            if (problemCode && (type == typeof(ProblemDetails) || type == typeof(HttpValidationProblemDetails)))
            {
                schema.AdditionalPropertiesAllowed = true;
                schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
                schema.Properties["code"] = new OpenApiSchema { Type = JsonSchemaType.String };
            }
            return Task.CompletedTask;
        });
        options.AddOperationTransformer((operation, context, _) =>
        {
            // Read from the endpoint, never assumed: this is what shows a route that lost its authorization.
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            if (metadata.OfType<IAllowAnonymous>().Any() ||
                !metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<AuthorizationPolicy>().Any())
                return Task.CompletedTask;
            operation.Security = [new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(Bearer, context.Document)] = []
            }];
            // The authorization middleware answers these before the endpoint runs, so no endpoint lists them itself.
            operation.Responses ??= [];
            operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Unauthorized" });
            if (metadata.OfType<AuthorizationPolicy>().Any() ||
                metadata.OfType<IAuthorizeData>().Any(data => data.Policy is not null || data.Roles is not null))
                operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Forbidden" });
            return Task.CompletedTask;
        });
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[Bearer] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", Description = bearerDescription
            };
            // TLS ends at the gateway, so the request the API sees is plain http. Leave servers out and Swagger
            // UI calls the origin it was loaded from.
            document.Servers = [];
            // A property that may be null says so where it refers to the enum, so the enum itself is never null.
            foreach (var schema in (document.Components.Schemas?.Values ?? []).OfType<OpenApiSchema>())
            {
                if (schema.Enum is null && schema.Extensions?.ContainsKey(EnumValues) != true) continue;
                schema.Type &= ~JsonSchemaType.Null;
                schema.Enum = schema.Enum?.Where(value => value is not null && value.GetValueKind() != JsonValueKind.Null).ToList();
            }
            return Task.CompletedTask;
        });
        return options;
    }

    // The framework describes a number as "integer or string" because the serializer also reads quoted numbers. The
    // contract is the number; the leniency is not something callers should build on.
    private static void DescribeNumber(OpenApiSchema schema)
    {
        // A number route constraint ({id:long}) already leaves out the string, but not its pattern.
        if (schema.Type is not { } type || !(type.HasFlag(JsonSchemaType.Integer) || type.HasFlag(JsonSchemaType.Number)))
            return;
        schema.Type = type & ~JsonSchemaType.String;
        schema.Pattern = null;
    }

    private static void DescribeEnum(OpenApiSchema schema, Type type, JsonSerializerOptions json)
    {
        if (type.IsEnum) Describe(schema, type, nullable: false, json);
        else if (Nullable.GetUnderlyingType(type) is { IsEnum: true } underlying) Describe(schema, underlying, nullable: true, json);
        else if (type.IsGenericType && type.GetGenericArguments() is [{ IsEnum: true } element] &&
                 typeof(IEnumerable).IsAssignableFrom(type) && IsText(element, json))
        {
            var items = new OpenApiSchema();
            Describe(items, element, nullable: false, json);
            schema.Items = items;
        }
    }

    private static void Describe(OpenApiSchema schema, Type type, bool nullable, JsonSerializerOptions json)
    {
        if (IsText(type, json))
        {
            // Travels as its JsonStringEnumMemberName code.
            schema.Type = JsonSchemaType.String | (nullable ? JsonSchemaType.Null : 0);
            schema.Enum = [.. Members(type).Select(member => JsonSerializer.SerializeToNode(member.Value, type, json)!)];
            if (nullable) schema.Enum.Add(null!);
            return;
        }
        // Travels as its number. The values are named in an extension rather than listed as "enum": NSwag turns a
        // nullable reference to an integer enum into an empty class, so the clients would lose the value.
        schema.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        var numbers = Members(type)
            .Select(member => (member.Name, Number: Convert.ToInt64(member.Value, CultureInfo.InvariantCulture))).ToList();
        schema.Extensions[EnumValues] = new JsonNodeExtension(
            new JsonObject(numbers.Select(member => KeyValuePair.Create(member.Name, (JsonNode?)member.Number))));
        if (string.IsNullOrEmpty(schema.Description))
            schema.Description = string.Join(", ", numbers.Select(member => $"{member.Number} = {member.Name}")) + ".";
    }

    private static IEnumerable<(object Value, string Name)> Members(Type type) =>
        Enum.GetNames(type).Select(name => (Value: Enum.Parse(type, name), Name: name));

    private static bool IsText(Type type, JsonSerializerOptions json) =>
        JsonSerializer.SerializeToNode(Enum.GetValues(type).GetValue(0), type, json)?.GetValueKind() == JsonValueKind.String;
}
