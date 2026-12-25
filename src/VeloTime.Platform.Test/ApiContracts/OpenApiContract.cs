using System.Globalization;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace VeloTime.Platform.Test.ApiContracts;

/// <summary>
/// Reads an OpenAPI document and compares two of them on what a caller can observe: routes, parameters, bodies,
/// statuses, schemas and who may call. Prose, tags, ordering and the way shared parts are factored out do not count.
/// </summary>
public static class OpenApiContract
{
    // Keywords that never change what goes over the wire. They are only dropped where the document's own keywords are
    // expected; a schema property that happens to be called "description" stays.
    private static readonly HashSet<string> Prose =
        ["summary", "description", "tags", "title", "example", "examples", "externalDocs"];

    // Objects whose keys are names chosen by the contract rather than OpenAPI keywords.
    private static readonly HashSet<string> NameMaps =
    [
        "paths", "properties", "patternProperties", "schemas", "responses", "headers", "content", "securitySchemes",
        "encoding", "callbacks", "links", "mapping", "x-enum-values"
    ];

    private static readonly HashSet<string> UnorderedLists = ["required", "enum", "type", "oneOf", "anyOf", "allOf", "security"];

    /// <summary>Reads a YAML or JSON document (JSON is YAML).</summary>
    public static JsonObject Read(string path)
    {
        using var reader = new StreamReader(path);
        var yaml = new YamlStream();
        yaml.Load(reader);
        return (JsonObject)ToJson(yaml.Documents.Single().RootNode)!;
    }

    /// <summary>The differences, one line each; empty when the host implements the specification.</summary>
    public static IReadOnlyList<string> Differences(JsonObject specification, JsonObject host)
    {
        var differences = new List<string>();
        Compare("", Contract(specification), Contract(host), differences);
        return differences;
    }

    private static JsonObject Contract(JsonObject document) => new()
    {
        // Not used by either side, and compared so that it stays that way: it would apply to every operation that has
        // no security of its own, which the operation comparison would not see.
        ["security for the whole API"] = Canonical(document["security"], "security", document) ?? new JsonArray(),
        ["paths"] = Canonical(document["paths"], "paths", document),
        ["schemas"] = Canonical(document["components"]?["schemas"], "schemas", document),
        ["securitySchemes"] = Canonical(document["components"]?["securitySchemes"], "securitySchemes", document)
    };

    private static JsonNode? Canonical(JsonNode? node, string key, JsonObject document)
    {
        if (node is JsonArray list)
        {
            var items = list.Select(item => Canonical(item, "", document));
            // Parameters are identified by where they are and what they are called, so their position means nothing.
            if (key == "parameters")
                return new JsonObject(items.Select(item => KeyValuePair.Create($"{item!["in"]}:{item["name"]}", item))!);
            if (UnorderedLists.Contains(key)) items = items.OrderBy(item => item?.ToJsonString() ?? "null", StringComparer.Ordinal);
            return new JsonArray([.. items]);
        }
        if (node is not JsonObject map) return node?.DeepClone();

        map = Resolve(map, document);
        var isNames = NameMaps.Contains(key);
        var result = new JsonObject();
        foreach (var (name, value) in map)
        {
            if (!isNames && (Prose.Contains(name) || IsDefault(name, value))) continue;
            // Inside a map of names the key says nothing about the value's kind.
            result[name] = Canonical(value, isNames ? "" : name, document);
        }
        return result;
    }

    // The specification shares responses and parameters; the host writes each one out. Schemas stay references, since
    // their names are part of the contract (the clients' types are named after them).
    private static JsonObject Resolve(JsonObject map, JsonObject document)
    {
        while (map["$ref"] is JsonValue reference && reference.GetValue<string>() is var target &&
               target.StartsWith("#/components/", StringComparison.Ordinal) &&
               !target.StartsWith("#/components/schemas/", StringComparison.Ordinal))
        {
            JsonNode? found = document;
            foreach (var part in target[2..].Split('/')) found = found?[part];
            map = found as JsonObject ?? throw new InvalidDataException($"{target} does not exist.");
        }
        return map;
    }

    // Writing a default out and leaving it out are the same contract. Contract() rules out security for the whole API, so
    // "security: []" and no security both mean anonymous.
    private static bool IsDefault(string name, JsonNode? value) => name switch
    {
        "required" or "deprecated" => value is JsonValue flag && flag.TryGetValue<bool>(out var set) && !set,
        "security" or "parameters" => value is JsonArray { Count: 0 },
        _ => false
    };

    private static void Compare(string path, JsonNode? specification, JsonNode? host, List<string> differences)
    {
        if (specification is JsonObject expected && host is JsonObject actual)
        {
            foreach (var name in expected.Select(entry => entry.Key).Union(actual.Select(entry => entry.Key)))
            {
                var at = path.Length == 0 ? name : $"{path} > {name}";
                if (!actual.ContainsKey(name)) differences.Add($"{at}: in the specification, missing from the host");
                else if (!expected.ContainsKey(name)) differences.Add($"{at}: in the host, missing from the specification");
                else Compare(at, expected[name], actual[name], differences);
            }
        }
        else if (!JsonNode.DeepEquals(specification, host))
        {
            differences.Add($"{path}: the specification says {Text(specification)}, the host {Text(host)}");
        }
    }

    private static string Text(JsonNode? node) => node?.ToJsonString() ?? "null";

    private static JsonNode? ToJson(YamlNode node) => node switch
    {
        YamlMappingNode map => new JsonObject(map.Children.Select(entry =>
            KeyValuePair.Create(((YamlScalarNode)entry.Key).Value!, ToJson(entry.Value)))),
        YamlSequenceNode list => new JsonArray([.. list.Children.Select(ToJson)]),
        YamlScalarNode { Style: ScalarStyle.Plain } scalar => Plain(scalar.Value),
        YamlScalarNode scalar => JsonValue.Create(scalar.Value),
        _ => throw new InvalidDataException($"Unsupported YAML at {node.Start}.")
    };

    private static JsonNode? Plain(string? value) => value switch
    {
        null or "" or "~" or "null" => null,
        "true" => JsonValue.Create(true),
        "false" => JsonValue.Create(false),
        // One numeric type, so that 1 and 1.0 compare equal.
        _ when decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) =>
            JsonValue.Create(number / 1.0000000000000000000000000000m),
        _ => JsonValue.Create(value)
    };
}
