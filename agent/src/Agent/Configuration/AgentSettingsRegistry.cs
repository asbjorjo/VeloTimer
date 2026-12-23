using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using VeloTime.Agent.Interface;

namespace VeloTime.Agent.Configuration;

/// <summary>
/// The settings sections the agent reports and accepts from the platform. A section is one or more options classes:
/// a root class whose settings are the section's own, and named groups, each bound from its own configuration path
/// (the library's <c>agent</c> section is only groups: <c>replay</c> from <c>Agent:Replay</c>, <c>outbox</c> from
/// <c>MessageBus</c>, and so on).
/// </summary>
public sealed class AgentSettingsRegistry
{
    private readonly List<Section> sections = [];

    /// <param name="Reported">Whether the schema report includes the part, asked at each report; null for always.</param>
    internal sealed record Part(string? Group, Type Type, string ConfigurationPath, JsonObject Schema, Func<bool>? Reported = null);

    internal sealed class Section(string name)
    {
        public string Name { get; } = name;
        public List<Part> Parts { get; } = [];

        /// <param name="all">Also the parts that are not reported.</param>
        public JsonObject Schema(bool all = false)
        {
            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var part in Parts)
            {
                if (!all && part.Reported?.Invoke() == false) continue;
                if (part.Group is { } group)
                {
                    properties[group] = part.Schema.DeepClone();
                    continue;
                }
                foreach (var (key, value) in part.Schema["properties"]!.AsObject()) properties[key] = value!.DeepClone();
                if (part.Schema["required"] is JsonArray names) foreach (var n in names) required.Add(n!.DeepClone());
            }
            var schema = new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties };
            if (required.Count > 0) schema["required"] = required;
            return schema;
        }
    }

    /// <summary>Raised after a section is added, so the remote configuration maps the new keys.</summary>
    internal event Action? Changed;

    internal IReadOnlyList<Section> Sections => sections;

    /// <summary>
    /// Adds <typeparamref name="T"/> to <paramref name="section"/>: as the section's own settings, or as the group
    /// <paramref name="group"/>. Throws if the result falls outside the schema dialect, so a mistake shows on the
    /// agent's first start rather than in Admin.
    /// </summary>
    public void Add<T>(string section, string configurationPath, string? group = null) where T : class, new() =>
        Add(typeof(T), section, configurationPath, group);

    /// <param name="reported">For settings that matter only to some agents: whether this one reports them. They bind and validate either way.</param>
    internal void Add(Type type, string section, string configurationPath, string? group, Func<bool>? reported = null)
    {
        var entry = sections.SingleOrDefault(s => s.Name == section);
        if (entry is null) sections.Add(entry = new Section(section));
        if (entry.Parts.Any(p => p.Group == group))
            throw new InvalidOperationException(group is null
                ? $"Settings section {section} already has its own settings class."
                : $"Settings section {section} already has a group {group}.");
        entry.Parts.Add(new Part(group, type, configurationPath, AgentSettingsSchema.For(type), reported));
        var errors = AgentSettingsSchema.Check(section, entry.Schema(all: true));
        if (errors.Count > 0)
        {
            entry.Parts.RemoveAt(entry.Parts.Count - 1);
            if (entry.Parts.Count == 0) sections.Remove(entry);
            throw new InvalidOperationException($"{type.Name} cannot be reported as agent settings: {string.Join(" ", errors)}");
        }
        Changed?.Invoke();
    }

    /// <summary>The schema report: one schema per section.</summary>
    public Dictionary<string, JsonElement> Schemas() =>
        sections.ToDictionary(s => s.Name, s => JsonSerializer.SerializeToElement(s.Schema()), StringComparer.Ordinal);

    /// <summary>
    /// Configuration keys for <paramref name="configuration"/>, each with the setting it came from
    /// (<c>section.key</c> or <c>section.group.key</c>). Sections this agent does not know are left out.
    /// </summary>
    internal Dictionary<string, Setting> Flatten(AgentConfigurationV1? configuration) => Flatten(configuration, null);

    /// <param name="lists">Receives each list setting's configuration key, setting and length.</param>
    internal Dictionary<string, Setting> Flatten(AgentConfigurationV1? configuration, List<(string Key, string Path, int Count)>? lists)
    {
        var data = new Dictionary<string, Setting>(StringComparer.OrdinalIgnoreCase);
        if (configuration is null) return data;
        foreach (var (name, values) in configuration.Sections)
        {
            var section = sections.SingleOrDefault(s => s.Name == name);
            if (section is null || values.ValueKind != JsonValueKind.Object) continue;
            var root = section.Parts.SingleOrDefault(p => p.Group is null);
            foreach (var property in values.EnumerateObject())
            {
                if (section.Parts.SingleOrDefault(p => p.Group == property.Name) is { } group)
                {
                    if (property.Value.ValueKind != JsonValueKind.Object) continue;
                    foreach (var setting in property.Value.EnumerateObject())
                        Add(data, lists, $"{group.ConfigurationPath}:{setting.Name}", $"{name}.{property.Name}.{setting.Name}",
                            IsRestart(group.Schema, setting.Name), setting.Value);
                }
                else if (root is not null)
                {
                    var schema = root.Schema;
                    var restart = IsRestart(schema, property.Name);
                    if (property.Value.ValueKind == JsonValueKind.Object
                        && schema["properties"]?[property.Name] is JsonObject groupSchema)
                    {
                        foreach (var setting in property.Value.EnumerateObject())
                            Add(data, lists, $"{root.ConfigurationPath}:{property.Name}:{setting.Name}", $"{name}.{property.Name}.{setting.Name}",
                                restart || IsRestart(groupSchema, setting.Name), setting.Value);
                    }
                    else
                        Add(data, lists, $"{root.ConfigurationPath}:{property.Name}", $"{name}.{property.Name}", restart, property.Value);
                }
            }
        }
        return data;
    }

    /// <summary>Records of <paramref name="configuration"/> that set nothing, as <c>section.list[n]</c> or <c>section.group.list[n]</c>.</summary>
    private static IEnumerable<string> EmptyRecords(AgentConfigurationV1 configuration)
    {
        static IEnumerable<string> Walk(string path, JsonElement value, int depth)
        {
            if (value.ValueKind == JsonValueKind.Object && depth < 2)
            {
                foreach (var property in value.EnumerateObject())
                    foreach (var found in Walk($"{path}.{property.Name}", property.Value, depth + 1)) yield return found;
            }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object && !item.EnumerateObject().Any()) yield return $"{path}[{index}]";
                    index++;
                }
            }
        }
        return configuration.Sections.SelectMany(section => Walk(section.Key, section.Value, 0));
    }

    internal readonly record struct Setting(string Path, string? Value, bool Restart);

    private static void Add(Dictionary<string, Setting> data, List<(string Key, string Path, int Count)>? lists, string key,
        string path, bool restart, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                lists?.Add((key, path, value.GetArrayLength()));
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    var itemKey = $"{key}:{index++}";
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        data[itemKey] = new Setting(path, Text(item), restart);
                        continue;
                    }
                    // A record binds as Key:0:Host, Key:0:Port, ... (a null would reset the binder's item to the type
                    // default, so settings the record leaves out are left out; Validate refuses local ones in their place).
                    foreach (var setting in item.EnumerateObject())
                        if (setting.Value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                            data[$"{itemKey}:{setting.Name}"] = new Setting(path, Text(setting.Value), restart);
                }
                break;
            case JsonValueKind.Object:
                break;
            default:
                data[key] = new Setting(path, Text(value), restart);
                break;
        }
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText()
    };

    private static bool IsRestart(JsonObject schema, string key) =>
        schema[AgentConfiguration.Keywords.Restart]?.GetValue<bool>() == true
        || schema["properties"]?[key]?[AgentConfiguration.Keywords.Restart]?.GetValue<bool>() == true;

    /// <summary>
    /// Builds every registered options class from <paramref name="configuration"/> and runs its data annotations, as
    /// the agent will run them. Errors are <c>section.key: message</c>.
    /// </summary>
    internal List<string> Validate(IConfiguration configuration) => Validate(configuration, null);

    /// <summary>
    /// <see cref="Validate(IConfiguration)"/> for a version about to run: also refuses a list that a lower layer
    /// (appsettings) gives more entries than <paramref name="configuration"/>'s remote version does, since configuration
    /// layers merge lists by index and the remote list could not shorten it.
    /// </summary>
    internal List<string> Validate(IConfiguration configuration, AgentConfigurationV1? version)
    {
        var errors = new List<string>();
        var lists = new List<(string Key, string Path, int Count)>();
        var remote = Flatten(version, lists);
        // An empty record has no configuration keys and would be lost (Timing refuses it; this covers older platforms).
        if (version is not null)
            foreach (var path in EmptyRecords(version)) errors.Add($"{path}: set at least one setting.");
        foreach (var (key, path, count) in lists)
        {
            var effective = configuration.GetSection(key).GetChildren().Count();
            if (effective > count)
                errors.Add($"{path}: {effective - count} more entries are set in the agent's local files; remove them there to set this list here.");
            // A local setting inside a remote record would merge into it (lists of records, issue #440).
            for (var index = 0; index < count; index++)
                foreach (var setting in configuration.GetSection($"{key}:{index}").GetChildren())
                    if (!remote.ContainsKey(setting.Path))
                        errors.Add($"{path}[{index}].{AgentSettingsSchema.Json.PropertyNamingPolicy!.ConvertName(setting.Key)}: "
                                   + "also set in the agent's local files; remove it there to set this list here.");
        }
        foreach (var section in sections)
        foreach (var part in section.Parts)
        {
            var prefix = part.Group is null ? section.Name : $"{section.Name}.{part.Group}";
            object instance;
            try
            {
                instance = Activator.CreateInstance(part.Type)!;
                configuration.GetSection(part.ConfigurationPath).Bind(instance);
            }
            catch (Exception exception) when (exception is InvalidOperationException or FormatException)
            {
                errors.Add($"{prefix}: {exception.GetBaseException().Message}");
                continue;
            }
            ValidateObject(instance, prefix, errors);
        }
        return errors;
    }

    /// <summary>Data annotations on <paramref name="instance"/> and on every nested settings class under it.</summary>
    private static void ValidateObject(object instance, string prefix, List<string> errors)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true))
            foreach (var result in results)
            {
                var members = result.MemberNames.Select(m => AgentSettingsSchema.Json.PropertyNamingPolicy!.ConvertName(m)).ToList();
                errors.Add(members.Count == 0
                    ? $"{prefix}: {result.ErrorMessage}"
                    : string.Join(" ", members.Select(m => $"{prefix}.{m}: {result.ErrorMessage}")));
            }
        foreach (var property in instance.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            var type = property.PropertyType;
            if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
            var name = $"{prefix}.{AgentSettingsSchema.Json.PropertyNamingPolicy!.ConvertName(property.Name)}";
            // Interfaces (IList<T>, IEnumerable<T>) are record lists too, so this comes before the class check.
            if (AgentSettingsSchema.RecordType(type) is not null)
            {
                // Each record of a list of records, as list[0], list[1], ...
                if (property.GetValue(instance) is System.Collections.IEnumerable records)
                {
                    var index = 0;
                    foreach (var record in records)
                        if (record is not null) ValidateObject(record, $"{name}[{index++}]", errors);
                        else index++;
                }
                continue;
            }
            if (!type.IsClass || type == typeof(string) || type == typeof(Uri) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type)) continue;
            if (property.GetValue(instance) is { } nested) ValidateObject(nested, name, errors);
        }
    }

}
