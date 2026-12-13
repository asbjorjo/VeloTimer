using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VeloTime.Agent.Interface;

/// <summary>
/// The JSON Schema subset agents describe their settings in (docs/agent-remote-configuration-plan.md, section 2), and
/// the check of setting values against it. Written for the subset rather than with a general validator, so the admin
/// form can render everything that passes.
/// </summary>
public static class AgentConfigurationSchemaValidator
{
    private static readonly HashSet<string> ScalarTypes = ["string", "integer", "number", "boolean"];
    private static readonly HashSet<string> Annotations =
    [
        "title", "description", "default", "$schema", "$comment",
        AgentConfiguration.Keywords.Secret, AgentConfiguration.Keywords.Restart, AgentConfiguration.Keywords.Order
    ];
    private static readonly HashSet<string> ScalarKeywords =
        ["type", "enum", "format", "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "minLength", "maxLength", "pattern"];
    private static readonly HashSet<string> ArrayKeywords = ["type", "items", "minItems", "maxItems"];
    private static readonly HashSet<string> ObjectKeywords = ["type", "properties", "required", "additionalProperties"];
    private static readonly HashSet<string> SupportedFormats =
    [
        AgentConfiguration.Formats.DateTime, AgentConfiguration.Formats.TimeSpan,
        AgentConfiguration.Formats.Uri, AgentConfiguration.Formats.Hostname
    ];
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex SectionName = new(AgentConfiguration.SectionNamePattern, RegexOptions.CultureInvariant);
    private static readonly Regex KeyName = new(AgentConfiguration.KeyPattern, RegexOptions.CultureInvariant);

    /// <summary>
    /// Problems that keep a reported section schema out of the subset, as <c>section.key: message</c>; empty when it
    /// is supported.
    /// </summary>
    public static List<string> CheckSchema(string section, JsonElement schema)
    {
        var errors = new List<string>();
        if (!SectionName.IsMatch(section))
        {
            errors.Add($"{section}: section names must match {AgentConfiguration.SectionNamePattern}.");
            return errors;
        }
        CheckObject(section, schema, Level.Section, errors);
        return errors;
    }

    /// <summary>Where an object schema sits: the section, a group in it, or the items of a list of records.</summary>
    private enum Level { Section, Group, Item }

    private static void CheckObject(string path, JsonElement schema, Level level, List<string> errors)
    {
        if (schema.ValueKind != JsonValueKind.Object || TypeOf(schema, errors, path) is not ("object", _))
        {
            errors.Add($"{path}: must be a schema of type object.");
            return;
        }
        Unsupported(path, schema, ObjectKeywords, errors);
        CheckAnnotations(path, schema, errors);
        if (IsTrue(schema, AgentConfiguration.Keywords.Secret))
            errors.Add($"{path}: only string settings can be secret.");
        if (schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind != JsonValueKind.False)
            errors.Add($"{path}: additionalProperties may only be false.");
        if (!schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: properties is missing.");
            return;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in properties.EnumerateObject())
        {
            var propertyPath = $"{path}.{property.Name}";
            names.Add(property.Name);
            if (!KeyName.IsMatch(property.Name))
            {
                errors.Add($"{propertyPath}: setting names must match {AgentConfiguration.KeyPattern}.");
                continue;
            }
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{propertyPath}: must be a schema object.");
                continue;
            }
            switch (TypeOf(property.Value, errors, propertyPath))
            {
                case ("object" or "array", _) when level == Level.Item:
                    errors.Add($"{propertyPath}: list items can only hold strings, numbers or booleans.");
                    break;
                case ("object", _) when level == Level.Group:
                    errors.Add($"{propertyPath}: groups cannot be nested.");
                    break;
                case ("object", _):
                    CheckObject(propertyPath, property.Value, Level.Group, errors);
                    break;
                case ("array", _):
                    CheckArray(propertyPath, property.Value, errors);
                    break;
                case ({ } type, _):
                    CheckScalar(propertyPath, type, property.Value, errors);
                    if (level == Level.Item && (IsTrue(property.Value, AgentConfiguration.Keywords.Secret)
                                                || IsTrue(property.Value, AgentConfiguration.Keywords.Restart)))
                        errors.Add($"{propertyPath}: item settings cannot be secret (lists hold no secrets) or restart (mark the whole list instead).");
                    break;
            }
        }
        if (schema.TryGetProperty("required", out var required))
        {
            if (required.ValueKind != JsonValueKind.Array)
                errors.Add($"{path}: required must be an array.");
            else
                foreach (var name in required.EnumerateArray())
                    if (name.ValueKind != JsonValueKind.String || !names.Contains(name.GetString()!))
                        errors.Add($"{path}: required names an unknown setting {name}.");
        }
    }

    private static void CheckArray(string path, JsonElement schema, List<string> errors)
    {
        Unsupported(path, schema, ArrayKeywords, errors);
        CheckAnnotations(path, schema, errors);
        CheckCount(path, schema, "minItems", errors);
        CheckCount(path, schema, "maxItems", errors);
        if (IsTrue(schema, AgentConfiguration.Keywords.Secret))
            errors.Add($"{path}: only string settings can be secret.");
        if (!schema.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path}: items is missing.");
            return;
        }
        var itemType = TypeOf(items, errors, path + "[]");
        if (itemType is ({ } type, _) && ScalarTypes.Contains(type))
            CheckScalar(path + "[]", type, items, errors);
        else if (itemType is ("object", _))
        {
            // A list of records (issue #440): each item an object of scalar settings, one level deep.
            CheckObject(path + "[]", items, Level.Item, errors);
        }
        else
        {
            errors.Add($"{path}: array items must be strings, numbers, booleans or objects.");
            return;
        }
        if (IsTrue(items, AgentConfiguration.Keywords.Secret) || IsTrue(items, AgentConfiguration.Keywords.Restart))
            errors.Add($"{path}[]: secret and restart apply to the whole setting, not its items.");
    }

    private static void CheckScalar(string path, string type, JsonElement schema, List<string> errors)
    {
        Unsupported(path, schema, ScalarKeywords, errors);
        CheckAnnotations(path, schema, errors);
        CheckCount(path, schema, "minLength", errors);
        CheckCount(path, schema, "maxLength", errors);
        foreach (var bound in new[] { "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum" })
            if (schema.TryGetProperty(bound, out var value) && (value.ValueKind != JsonValueKind.Number || !double.IsFinite(value.GetDouble())))
                errors.Add($"{path}: {bound} must be a number.");
        if (schema.TryGetProperty("pattern", out var patternValue) && patternValue.ValueKind != JsonValueKind.String)
            errors.Add($"{path}: pattern must be text.");
        if (schema.TryGetProperty("format", out var format)
            && (format.ValueKind != JsonValueKind.String || !SupportedFormats.Contains(format.GetString()!)))
            errors.Add($"{path}: format {format} is not supported.");
        if (schema.TryGetProperty("pattern", out var pattern) && pattern.ValueKind == JsonValueKind.String)
        {
            try
            {
                _ = new Regex(pattern.GetString() ?? "", RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                errors.Add($"{path}: pattern is not a valid regular expression.");
            }
        }
        if (IsTrue(schema, AgentConfiguration.Keywords.Secret) && type != "string")
            errors.Add($"{path}: only string settings can be secret.");
        if (schema.TryGetProperty("enum", out var values) && values.ValueKind != JsonValueKind.Array)
            errors.Add($"{path}: enum must be an array.");
    }

    private static void CheckCount(string path, JsonElement schema, string keyword, List<string> errors)
    {
        if (schema.TryGetProperty(keyword, out var value) && (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var count) || count < 0))
            errors.Add($"{path}: {keyword} must be a whole number, 0 or more.");
    }

    private static void CheckAnnotations(string path, JsonElement schema, List<string> errors)
    {
        foreach (var flag in new[] { AgentConfiguration.Keywords.Secret, AgentConfiguration.Keywords.Restart })
            if (schema.TryGetProperty(flag, out var value) && value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                errors.Add($"{path}: {flag} must be true or false.");
        if (schema.TryGetProperty(AgentConfiguration.Keywords.Order, out var order) && (order.ValueKind != JsonValueKind.Number || !order.TryGetInt32(out _)))
            errors.Add($"{path}: {AgentConfiguration.Keywords.Order} must be a whole number.");
        foreach (var text in new[] { "title", "description" })
            if (schema.TryGetProperty(text, out var value) && value.ValueKind != JsonValueKind.String)
                errors.Add($"{path}: {text} must be text.");
    }

    private static bool IsTrue(JsonElement schema, string keyword) =>
        schema.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.True;

    private static void Unsupported(string path, JsonElement schema, HashSet<string> allowed, List<string> errors)
    {
        foreach (var keyword in schema.EnumerateObject())
            if (!allowed.Contains(keyword.Name) && !Annotations.Contains(keyword.Name))
                errors.Add($"{path}: keyword {keyword.Name} is not supported.");
    }

    /// <summary>The schema's type, allowing <c>["type", "null"]</c> for nullable settings.</summary>
    private static (string? Type, bool Nullable) TypeOf(JsonElement schema, List<string>? errors, string path)
    {
        if (!schema.TryGetProperty("type", out var type))
        {
            errors?.Add($"{path}: type is missing.");
            return (null, false);
        }
        if (type.ValueKind == JsonValueKind.String && KnownType(type.GetString()))
            return (type.GetString(), false);
        if (type.ValueKind == JsonValueKind.Array && type.EnumerateArray().All(t => t.ValueKind == JsonValueKind.String))
        {
            var types = type.EnumerateArray().Select(t => t.GetString()).ToList();
            var others = types.Where(t => t != "null").ToList();
            if (others.Count == 1 && types.Count == 2 && KnownType(others[0]) && others[0] != "object")
                return (others[0], true);
        }
        errors?.Add($"{path}: type must be one of string, integer, number, boolean, array or object, optionally with null (not for objects).");
        return (null, false);
    }

    private static bool KnownType(string? type) => type is "array" or "object" || ScalarTypes.Contains(type ?? "");

    /// <summary>Whether the section schema marks <paramref name="key"/> (a key or <c>group.key</c>) as secret.</summary>
    public static bool IsSecret(JsonElement sectionSchema, string key) =>
        PropertySchema(sectionSchema, key) is { } property
        && property.TryGetProperty(AgentConfiguration.Keywords.Secret, out var secret) && secret.ValueKind == JsonValueKind.True;

    /// <summary>Every secret setting of the section, as keys relative to the section (<c>key</c> or <c>group.key</c>).</summary>
    public static IEnumerable<string> SecretKeys(JsonElement sectionSchema)
    {
        if (!sectionSchema.TryGetProperty("properties", out var properties)) yield break;
        foreach (var property in properties.EnumerateObject())
        {
            if (TypeOf(property.Value, null, "") is ("object", _))
            {
                foreach (var inner in SecretKeys(property.Value)) yield return $"{property.Name}.{inner}";
            }
            else if (IsTrue(property.Value, AgentConfiguration.Keywords.Secret))
                yield return property.Name;
        }
    }

    private static JsonElement? PropertySchema(JsonElement sectionSchema, string key)
    {
        var current = sectionSchema;
        foreach (var part in key.Split('.'))
        {
            if (!current.TryGetProperty("properties", out var properties) || !properties.TryGetProperty(part, out var next))
                return null;
            current = next;
        }
        return current;
    }

    /// <summary>
    /// Checks a section's values against its schema. <paramref name="values"/> holds non-secret values and any secret
    /// set in this save; <paramref name="keptSecrets"/> are secrets that stay as they are (keys relative to the
    /// section), counted as present but not checked. Returns <c>section.key: message</c> errors.
    /// </summary>
    public static List<string> CheckValues(string section, JsonElement sectionSchema, JsonElement values, IReadOnlySet<string> keptSecrets)
    {
        var errors = new List<string>();
        if (values.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
        {
            errors.Add($"{section}: values must be an object.");
            return errors;
        }
        CheckObjectValues(section, "", sectionSchema, values, keptSecrets, errors);
        return errors;
    }

    private static void CheckObjectValues(string section, string prefix, JsonElement schema, JsonElement values,
        IReadOnlySet<string> keptSecrets, List<string> errors)
    {
        var properties = schema.GetProperty("properties");
        var present = new HashSet<string>(StringComparer.Ordinal);
        if (values.ValueKind == JsonValueKind.Object)
        {
            foreach (var value in values.EnumerateObject())
            {
                var key = prefix + value.Name;
                var path = $"{section}.{key}";
                if (!properties.TryGetProperty(value.Name, out var property))
                {
                    errors.Add($"{path}: unknown setting.");
                    continue;
                }
                if (value.Value.ValueKind == JsonValueKind.Null)
                {
                    if (TypeOf(property, null, path) is (_, false))
                        errors.Add($"{path}: a value is required.");
                    else
                    {
                        present.Add(value.Name);
                        if (property.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array
                            && !options.EnumerateArray().Any(o => o.ValueKind == JsonValueKind.Null))
                            errors.Add($"{path}: must be one of {string.Join(", ", options.EnumerateArray().Select(o => o.ToString()))}.");
                    }
                    continue;
                }
                present.Add(value.Name);
                switch (TypeOf(property, null, path))
                {
                    case ("object", _):
                        if (value.Value.ValueKind != JsonValueKind.Object) errors.Add($"{path}: must be a group of settings.");
                        else CheckObjectValues(section, key + ".", property, value.Value, keptSecrets, errors);
                        break;
                    case ("array", _):
                        CheckArrayValue(path, property, value.Value, errors);
                        break;
                    case ({ } type, _):
                        CheckScalarValue(path, type, property, value.Value, errors);
                        break;
                }
            }
        }
        foreach (var property in properties.EnumerateObject())
        {
            if (keptSecrets.Contains(prefix + property.Name)) present.Add(property.Name);
            // A group the values leave out but a kept secret lives in is delivered, so its other settings are checked too.
            if (!present.Contains(property.Name) && TypeOf(property.Value, null, "") is ("object", _)
                && keptSecrets.Any(k => k.StartsWith(prefix + property.Name + ".", StringComparison.Ordinal)))
            {
                present.Add(property.Name);
                CheckObjectValues(section, prefix + property.Name + ".", property.Value, EmptyObject, keptSecrets, errors);
            }
        }
        if (schema.TryGetProperty("required", out var required))
            foreach (var name in required.EnumerateArray().Select(n => n.GetString()!))
                if (!present.Contains(name))
                {
                    errors.Add($"{section}.{prefix}{name}: a value is required.");
                }
    }

    private static readonly IReadOnlySet<string> NoSecrets = new HashSet<string>();

    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();

    private static void CheckArrayValue(string path, JsonElement schema, JsonElement value, List<string> errors)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{path}: must be a list.");
            return;
        }
        var count = value.GetArrayLength();
        if (schema.TryGetProperty("minItems", out var min) && count < min.GetInt32()) errors.Add($"{path}: at least {min} items.");
        if (schema.TryGetProperty("maxItems", out var max) && count > max.GetInt32()) errors.Add($"{path}: at most {max} items.");
        var items = schema.GetProperty("items");
        var (type, nullable) = TypeOf(items, null, path);
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            var itemPath = $"{path}[{index++}]";
            if (type == "object")
            {
                if (item.ValueKind != JsonValueKind.Object) errors.Add($"{itemPath}: must be a group of settings.");
                // Configuration has no way to deliver an empty record, so it would be lost on the way to the agent.
                else if (!item.EnumerateObject().Any()) errors.Add($"{itemPath}: set at least one setting.");
                else CheckObjectValues(itemPath, "", items, item, NoSecrets, errors);
                continue;
            }
            if (item.ValueKind == JsonValueKind.Null)
            {
                if (!nullable) errors.Add($"{itemPath}: a value is required.");
                else if (items.TryGetProperty("enum", out var allowed) && !allowed.EnumerateArray().Any(o => o.ValueKind == JsonValueKind.Null))
                    errors.Add($"{itemPath}: must be one of {string.Join(", ", allowed.EnumerateArray().Select(o => o.ToString()))}.");
                continue;
            }
            CheckScalarValue(itemPath, type!, items, item, errors);
        }
    }

    private static void CheckScalarValue(string path, string type, JsonElement schema, JsonElement value, List<string> errors)
    {
        switch (type)
        {
            case "string" when value.ValueKind != JsonValueKind.String:
                errors.Add($"{path}: must be text.");
                return;
            case "boolean" when value.ValueKind is not (JsonValueKind.True or JsonValueKind.False):
                errors.Add($"{path}: must be true or false.");
                return;
            case "integer" when value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out _):
                errors.Add($"{path}: must be a whole number.");
                return;
            case "number" when value.ValueKind != JsonValueKind.Number:
                errors.Add($"{path}: must be a number.");
                return;
        }
        if (schema.TryGetProperty("enum", out var allowed) && allowed.ValueKind == JsonValueKind.Array
            && !allowed.EnumerateArray().Any(option => JsonElement.DeepEquals(option, value)))
            errors.Add($"{path}: must be one of {string.Join(", ", allowed.EnumerateArray().Select(o => o.ToString()))}.");
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (schema.TryGetProperty("minimum", out var minimum) && Compare(value, minimum) < 0) errors.Add($"{path}: at least {minimum}.");
            if (schema.TryGetProperty("maximum", out var maximum) && Compare(value, maximum) > 0) errors.Add($"{path}: at most {maximum}.");
            if (schema.TryGetProperty("exclusiveMinimum", out var above) && Compare(value, above) <= 0) errors.Add($"{path}: more than {above}.");
            if (schema.TryGetProperty("exclusiveMaximum", out var below) && Compare(value, below) >= 0) errors.Add($"{path}: less than {below}.");
        }
        if (value.ValueKind != JsonValueKind.String) return;
        var text = value.GetString()!;
        if (schema.TryGetProperty("minLength", out var minLength) && text.Length < minLength.GetInt32()) errors.Add($"{path}: at least {minLength} characters.");
        if (schema.TryGetProperty("maxLength", out var maxLength) && text.Length > maxLength.GetInt32()) errors.Add($"{path}: at most {maxLength} characters.");
        if (schema.TryGetProperty("pattern", out var pattern))
        {
            try
            {
                if (!Regex.IsMatch(text, pattern.GetString()!, RegexOptions.CultureInvariant, RegexTimeout))
                    errors.Add($"{path}: does not match {pattern.GetString()}.");
            }
            catch (RegexMatchTimeoutException)
            {
                errors.Add($"{path}: could not be checked against its pattern.");
            }
        }
        if (schema.TryGetProperty("format", out var format) && !MatchesFormat(format.GetString(), text))
            errors.Add($"{path}: not a valid {format.GetString()}.");
    }

    /// <summary>Compares two JSON numbers exactly when both fit a decimal (every whole number of 64 bits does), else as doubles.</summary>
    private static int Compare(JsonElement value, JsonElement bound) =>
        value.TryGetDecimal(out var exact) && bound.TryGetDecimal(out var exactBound)
            ? exact.CompareTo(exactBound)
            : value.GetDouble().CompareTo(bound.GetDouble());

    private static bool MatchesFormat(string? format, string text) => format switch
    {
        AgentConfiguration.Formats.DateTime =>
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) && time.Kind == DateTimeKind.Utc,
        AgentConfiguration.Formats.TimeSpan => TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out _),
        AgentConfiguration.Formats.Uri => Uri.TryCreate(text, UriKind.Absolute, out _),
        AgentConfiguration.Formats.Hostname => Uri.CheckHostName(text) != UriHostNameType.Unknown,
        _ => true
    };
}
