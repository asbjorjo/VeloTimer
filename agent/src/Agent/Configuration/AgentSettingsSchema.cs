using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using VeloTime.Agent.Interface;

namespace VeloTime.Agent.Configuration;

/// <summary>
/// Turns an options class into a section schema in the dialect Timing and Admin understand
/// (docs/agent-remote-configuration-plan.md, section 2): System.Text.Json's schema exporter, then data annotations
/// mapped onto it. Setting names are the camelCase property names; configuration keys are case-insensitive, so
/// <c>trackSlug</c> binds to <c>TrackSlug</c>.
/// </summary>
public static class AgentSettingsSchema
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    /// <summary>The schema of <paramref name="type"/>'s public settings, as an object schema.</summary>
    public static JsonObject For(Type type)
    {
        var schema = Json.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = Transform
        }).AsObject();
        Finish(type, schema, inRecord: false);
        return schema;
    }

    /// <summary>
    /// Problems that keep <paramref name="schema"/> out of the dialect, as <c>section.key: message</c>; the same check
    /// Timing runs on the agent's report.
    /// </summary>
    public static List<string> Check(string section, JsonObject schema) =>
        AgentConfigurationSchemaValidator.CheckSchema(section, JsonSerializer.SerializeToElement(schema));

    private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode node)
    {
        if (node is not JsonObject schema) return node;
        var type = Nullable.GetUnderlyingType(context.TypeInfo.Type) ?? context.TypeInfo.Type;
        if (type == typeof(TimeSpan))
        {
            schema.Remove("pattern");
            schema.Remove("$comment");
            schema["format"] = AgentConfiguration.Formats.TimeSpan;
        }
        else if (type == typeof(Uri))
            schema["format"] = AgentConfiguration.Formats.Uri;
        if (schema.ContainsKey("enum") && !schema.ContainsKey("type"))
        {
            var nullable = schema["enum"]!.AsArray().Any(option => option is null);
            schema["type"] = nullable ? new JsonArray("string", "null") : "string";
        }
        if (context.PropertyInfo?.AttributeProvider is MemberInfo member) Annotate(member, type, schema);
        return schema;
    }

    private static void Annotate(MemberInfo member, Type type, JsonObject schema)
    {
        var isArray = type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
        if (member.GetCustomAttribute<DisplayAttribute>() is { } display)
        {
            if (display.GetName() is { Length: > 0 } name) schema["title"] = name;
            if (display.GetDescription() is { Length: > 0 } description) schema["description"] = description;
            if (display.GetOrder() is { } order) schema[AgentConfiguration.Keywords.Order] = order;
        }
        if (!schema.ContainsKey("description") && member.GetCustomAttribute<DescriptionAttribute>() is { Description.Length: > 0 } plain)
            schema["description"] = plain.Description;
        if (member.GetCustomAttribute<AgentSecretAttribute>() is not null) schema[AgentConfiguration.Keywords.Secret] = true;
        if (member.GetCustomAttribute<RestartRequiredAttribute>() is not null) schema[AgentConfiguration.Keywords.Restart] = true;
        if (member.GetCustomAttribute<RangeAttribute>() is { } range && IsNumber(type))
        {
            schema[range.MinimumIsExclusive ? "exclusiveMinimum" : "minimum"] = Number(range.Minimum);
            schema[range.MaximumIsExclusive ? "exclusiveMaximum" : "maximum"] = Number(range.Maximum);
        }
        if (member.GetCustomAttribute<StringLengthAttribute>() is { } length)
        {
            schema["maxLength"] = length.MaximumLength;
            if (length.MinimumLength > 0) schema["minLength"] = length.MinimumLength;
        }
        if (member.GetCustomAttribute<MinLengthAttribute>() is { } min) schema[isArray ? "minItems" : "minLength"] = min.Length;
        if (member.GetCustomAttribute<MaxLengthAttribute>() is { Length: >= 0 } max) schema[isArray ? "maxItems" : "maxLength"] = max.Length;
        if (member.GetCustomAttribute<RegularExpressionAttribute>() is { } regex) schema["pattern"] = regex.Pattern;
        if (member.GetCustomAttribute<UrlAttribute>() is not null) schema["format"] = AgentConfiguration.Formats.Uri;
        if (member.GetCustomAttribute<AllowedValuesAttribute>() is { } allowed)
            schema["enum"] = new JsonArray(allowed.Values.Select(v => v is null ? null : JsonSerializer.SerializeToNode(v, v.GetType(), Json)).ToArray());
    }

    /// <summary>Object schemas: <c>type</c> object, no extra keys, <c>required</c> from <see cref="RequiredAttribute"/>, defaults from a new instance.</summary>
    /// <param name="inRecord">A record's own settings: records hold no lists of records, so none are expanded (no recursion).</param>
    private static void Finish(Type type, JsonObject schema, bool inRecord)
    {
        schema["type"] = "object";
        schema["additionalProperties"] = false;
        schema.Remove("required");
        if (schema["properties"] is not JsonObject properties) return;
        var defaults = Activator.CreateInstance(type) is { } instance ? JsonSerializer.SerializeToNode(instance, type, Json) as JsonObject : null;
        var required = new JsonArray();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var name = Json.PropertyNamingPolicy!.ConvertName(property.Name);
            if (properties[name] is not JsonObject setting) continue;
            if (property.GetCustomAttribute<RequiredAttribute>() is not null) required.Add(name);
            // Configuration binding adds to a list's default items, so a remote list could never replace them.
            if (defaults?[name] is JsonArray { Count: > 0 })
                throw new InvalidOperationException(
                    $"{type.Name}.{property.Name} cannot be reported as an agent setting: list settings must default to empty.");
            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (IsSettingsClass(propertyType))
                Finish(propertyType, setting, inRecord);
            else if (!inRecord && RecordType(propertyType) is { } itemType)
            {
                // A list of records: each item is an object schema like a group's (issue #440). Exported afresh, since
                // the exporter writes a $ref for an item type it has already seen, which the dialect has no use for.
                var items = Json.GetJsonSchemaAsNode(itemType, new JsonSchemaExporterOptions
                {
                    TreatNullObliviousAsNonNullable = true,
                    TransformSchemaNode = Transform
                }).AsObject();
                Finish(itemType, items, inRecord: true);
                items.Remove("default");
                setting["items"] = items;
            }
            else if (defaults?[name] is { } value && setting[AgentConfiguration.Keywords.Secret] is null
                     && !(value is JsonValue text && text.TryGetValue<string>(out var s) && s.Length == 0))
                setting["default"] = value.DeepClone();
        }
        if (required.Count > 0) schema["required"] = required;
    }

    private static bool IsSettingsClass(Type type) =>
        type.IsClass && type != typeof(string) && type != typeof(Uri) && !typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    /// <summary>The item class of a list of records (<c>List&lt;T&gt;</c>, <c>T[]</c>, …), or null for any other type.</summary>
    internal static Type? RecordType(Type type)
    {
        if (type == typeof(string) || !typeof(System.Collections.IEnumerable).IsAssignableFrom(type)) return null;
        var item = type.IsArray
            ? type.GetElementType()
            : type.GetInterfaces().Append(type)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
        return item is not null && IsSettingsClass(item) ? item : null;
    }

    private static bool IsNumber(Type type) =>
        Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32
            or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;

    private static JsonNode Number(object value) => JsonValue.Create(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
}
