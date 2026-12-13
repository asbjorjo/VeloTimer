using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VeloTime.Module.Timing.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Components;

/// <summary>How a setting is edited, from its schema type and format.</summary>
public enum AgentSettingKind { Text, Integer, Number, Boolean, Choice, DateTime, Duration, Uri, List, Records }

/// <summary>What a save does with a secret setting.</summary>
public enum AgentSecretAction { Keep, Replace, Clear }

/// <summary>
/// One editable setting of the Configuration tab (docs/agent-remote-configuration-plan.md, section 7), read from the
/// agent's schema. Values are edited as text; empty means "leave it out", so the agent uses its default.
/// </summary>
public sealed class AgentSettingField
{
    public required string Section { get; init; }
    /// <summary>The group inside the section, or null for a setting at the section's top level.</summary>
    public string? Group { get; init; }
    public required string Key { get; init; }
    /// <summary><c>section.key</c> or <c>section.group.key</c>, as Timing names settings in errors and secrets.</summary>
    public string Path => Group is null ? $"{Section}.{Key}" : $"{Section}.{Group}.{Key}";
    public required string Title { get; init; }
    public string? Description { get; init; }
    public int Order { get; init; }
    public AgentSettingKind Kind { get; init; }
    /// <summary>For lists, how each item is edited.</summary>
    public AgentSettingKind ItemKind { get; init; }
    public bool Required { get; init; }
    public bool Secret { get; init; }
    public bool Restart { get; init; }
    /// <summary>The agent's default as text, for the hint; null when the schema has none.</summary>
    public string? Default { get; init; }
    public IReadOnlyList<string> Choices { get; init; } = [];
    /// <summary>Each choice's JSON value, so numbers and booleans are saved with their own type.</summary>
    public IReadOnlyDictionary<string, JsonElement> ChoiceValues { get; init; } = new Dictionary<string, JsonElement>();
    /// <summary>Limits from the schema as a short hint (range, length, pattern); null when there are none.</summary>
    public string? Limits { get; init; }

    /// <summary>The value being edited. Lists hold one item per line; booleans hold <c>true</c>/<c>false</c>.</summary>
    public string Value { get; set; } = "";
    /// <summary>Whether the saved version has the secret set (secrets only).</summary>
    public bool SecretSet { get; set; }
    public AgentSecretAction SecretAction { get; set; }
    /// <summary>The replacement secret while <see cref="SecretAction"/> is Replace.</summary>
    public string SecretValue { get; set; } = "";
    /// <summary>Problems Timing reported for this setting on the last save.</summary>
    public List<string> Errors { get; } = [];

    /// <summary>For lists of records (issue #440), each record's settings, edited like fields; their keys are the item setting names.</summary>
    public IReadOnlyList<AgentSettingField> Columns { get; init; } = [];
    /// <summary>For lists of records, the records being edited: item setting name to text, empty meaning "leave it out".</summary>
    public List<AgentRecord> Rows { get; } = [];

    public void AddRow() => Rows.Add(new AgentRecord(Columns));

    public void RemoveRow(int index) => Rows.RemoveAt(index);

    /// <summary>Moves a record one place up (-1) or down (+1); a move past either end does nothing.</summary>
    public void MoveRow(int index, int offset)
    {
        var target = index + offset;
        if (index < 0 || index >= Rows.Count || target < 0 || target >= Rows.Count) return;
        (Rows[index], Rows[target]) = (Rows[target], Rows[index]);
    }

    /// <summary>The edited value as text: <see cref="Value"/>, or the records written out for lists of records.</summary>
    internal string EditedText => Kind == AgentSettingKind.Records
        ? JsonSerializer.Serialize(Rows.Select(row => Columns.Select(column => row.State(column.Key))))
        : Value;

    /// <summary>
    /// The saved value as loaded (null when the version left the setting out) and its text. While the text is unchanged
    /// the saved JSON is sent back as it was, so a save never rewrites settings nobody touched (explicit nulls, empty
    /// strings and lists, padding, fractional seconds).
    /// </summary>
    internal JsonElement? Loaded { get; set; }
    internal string LoadedText { get; set; } = "";
}

/// <summary>
/// One record of a list of records: the text of each item setting, and for a loaded record the saved JSON of each
/// setting, sent back as it was while its text is unchanged (explicit nulls and empty strings survive edits elsewhere).
/// </summary>
public sealed class AgentRecord
{
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (JsonElement Json, string Text)> saved = new(StringComparer.Ordinal);

    public AgentRecord(IEnumerable<AgentSettingField> columns)
    {
        foreach (var column in columns) values[column.Key] = "";
    }

    /// <summary>The text of an item setting; empty means "leave it out".</summary>
    public string this[string key]
    {
        get => values.GetValueOrDefault(key, "");
        set => values[key] = value ?? "";
    }

    internal void Load(string key, JsonElement json, string text)
    {
        saved[key] = (json.Clone(), text);
        values[key] = text;
    }

    /// <summary>The saved JSON while the setting's text is unchanged, else null.</summary>
    internal JsonElement? Untouched(string key) =>
        saved.TryGetValue(key, out var value) && value.Text == this[key] ? value.Json : null;

    /// <summary>The setting as a save would see it: its untouched JSON, or its text.</summary>
    internal string State(string key) => Untouched(key) is { } json ? "j" + json.GetRawText() : "t" + this[key];
}

/// <summary>One changed setting between two versions.</summary>
public sealed record AgentSettingChange(string Path, string? Before, string? After);

/// <summary>
/// The editor's model: fields from the schema, filled from a saved version, turned back into a save request. Kept free
/// of components so it can be tested on its own.
/// </summary>
public sealed class AgentConfigurationForm
{
    private const string SecretKeyword = "x-velotime-secret";
    private const string RestartKeyword = "x-velotime-restart";
    private const string OrderKeyword = "x-velotime-order";

    /// <summary>The library's own section; shown last and collapsed as advanced settings.</summary>
    public const string AgentSection = "agent";

    public List<AgentSettingField> Fields { get; } = [];
    /// <summary>Problems Timing reported that no field owns (unknown sections, the comment, size).</summary>
    public List<string> OtherErrors { get; } = [];
    public string Comment { get; set; } = "";

    /// <summary>Section names in display order: the agent type's sections by name, then the library's.</summary>
    public IEnumerable<string> Sections => Fields.Select(f => f.Section).Distinct()
        .OrderBy(s => s == AgentSection).ThenBy(s => s, StringComparer.Ordinal);

    public static AgentConfigurationForm From(AgentConfigurationSchemaDTO schema, AgentConfigurationVersionDTO? version)
    {
        var form = new AgentConfigurationForm();
        foreach (var (section, sectionSchema) in schema.Sections)
            form.AddFields(section, null, sectionSchema);
        form.Fields.Sort((a, b) => (a.Section, a.Group ?? "", a.Order, a.Key).CompareTo((b.Section, b.Group ?? "", b.Order, b.Key)));
        form.Load(version, keepSecrets: false);
        return form;
    }

    /// <summary>
    /// Fills the fields from <paramref name="version"/> (null: every setting at its default). Restoring an older version
    /// keeps the secrets as they are now, since only the current secret values are stored.
    /// </summary>
    public void Load(AgentConfigurationVersionDTO? version, bool keepSecrets)
    {
        var values = version?.Values ?? [];
        loadedGroups.Clear();
        foreach (var (section, sectionValue) in values)
            if (sectionValue.ValueKind == JsonValueKind.Object)
                foreach (var property in sectionValue.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
                    if (schemaGroups.Contains((section, property.Name))) loadedGroups.Add((section, property.Name));
        foreach (var field in Fields)
        {
            field.Errors.Clear();
            if (field.Secret)
            {
                if (!keepSecrets) field.SecretSet = version?.SecretKeys.Contains(field.Path) == true;
                field.SecretAction = AgentSecretAction.Keep;
                field.SecretValue = "";
                continue;
            }
            field.Loaded = Find(values, field);
            if (field.Kind == AgentSettingKind.Records)
            {
                LoadRows(field, field.Loaded);
                field.LoadedText = field.EditedText;
                continue;
            }
            field.LoadedText = field.Loaded is { } value ? ToText(field, value) : "";
            field.Value = field.LoadedText;
        }
        OtherErrors.Clear();
        if (!keepSecrets) Comment = "";
        if (!keepSecrets) baseline = Snapshot();
    }

    private string baseline = "";

    /// <summary>Groups always sent, even with every setting at its default: required ones and those the loaded version had.</summary>
    private readonly HashSet<(string Section, string Group)> requiredGroups = [];
    private readonly HashSet<(string Section, string Group)> loadedGroups = [];
    /// <summary>Groups the current schema declares; a saved group the agent no longer has is not sent back.</summary>
    private readonly HashSet<(string Section, string Group)> schemaGroups = [];

    /// <summary>Whether anything was edited since the form was opened (restoring an old version counts as an edit).</summary>
    public bool IsDirty => Snapshot() != baseline;

    // What a save would send: values, the saved JSON they fall back to, kept groups, secret actions and the comment.
    private string Snapshot() => string.Join("\u0001", Fields
        .Select(f => f.Secret ? $"{f.SecretAction}\u0002{f.SecretValue}" : $"{f.EditedText}\u0002{f.Loaded?.GetRawText()}")
        .Concat(loadedGroups.Select(g => $"{g.Section}.{g.Group}").Order(StringComparer.Ordinal))
        .Append(Comment));

    /// <summary>The save request for the edited fields, or null with problems on the fields when a value can't be read.</summary>
    public SaveAgentConfigurationRequest? ToRequest(int expectedVersion)
    {
        foreach (var field in Fields) field.Errors.Clear();
        OtherErrors.Clear();
        var sections = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        var clear = new List<string>();
        foreach (var field in Fields)
        {
            if (field.Secret)
            {
                if (field.SecretAction == AgentSecretAction.Replace)
                {
                    if (field.SecretValue.Length == 0) field.Errors.Add("Enter the new value, or keep the current one.");
                    else secrets[field.Path] = field.SecretValue;
                }
                else if (field.SecretAction == AgentSecretAction.Clear && field.SecretSet) clear.Add(field.Path);
                continue;
            }
            JsonNode? node;
            if (field.Kind == AgentSettingKind.Records)
            {
                // Rebuilt even when untouched: unchanged settings keep their saved JSON, and item settings the agent no
                // longer reports are dropped (Timing would refuse them, with no field left to clear them).
                // No records leaves the setting out, unless the saved version had an explicit null or empty list.
                if (field.Rows.Count == 0 && field.Loaded is { ValueKind: JsonValueKind.Null }) node = null;
                else if (field.Rows.Count == 0 && !(field.Loaded is { ValueKind: JsonValueKind.Array } empty && empty.GetArrayLength() == 0)) continue;
                else if (ParseRows(field) is { } rows) node = rows;
                else continue;
            }
            else if (field.Loaded is { } loaded && field.EditedText == field.LoadedText) node = JsonNode.Parse(loaded.GetRawText());
            else if (string.IsNullOrWhiteSpace(field.Value)) continue;
            else if (Parse(field) is { } parsed) node = parsed;
            else continue;
            var target = sections.TryGetValue(field.Section, out var existing) ? existing : sections[field.Section] = [];
            if (field.Group is { } group)
            {
                if (target[group] is not JsonObject groupObject) target[group] = groupObject = [];
                groupObject[field.Key] = node;
            }
            else target[field.Key] = node;
        }
        if (Fields.Any(f => f.Errors.Count > 0)) return null;
        foreach (var (section, group) in requiredGroups.Concat(loadedGroups))
        {
            var target = sections.TryGetValue(section, out var existing) ? existing : sections[section] = [];
            if (target[group] is null) target[group] = new JsonObject();
        }
        return new SaveAgentConfigurationRequest
        {
            ExpectedVersion = expectedVersion,
            Values = sections.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value), StringComparer.Ordinal),
            Secrets = secrets.Count == 0 ? null : secrets,
            ClearSecrets = clear.Count == 0 ? null : clear,
            Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim()
        };
    }

    /// <summary>Puts Timing's <c>path: message</c> problems on their fields; the rest go to <see cref="OtherErrors"/>.</summary>
    public void ShowErrors(IEnumerable<string> errors)
    {
        foreach (var error in errors)
        {
            var colon = error.IndexOf(": ", StringComparison.Ordinal);
            var path = colon > 0 ? error[..colon] : "";
            var bracket = path.IndexOf('[');
            var item = bracket > 0 ? path[bracket..] : "";
            if (bracket > 0) path = path[..bracket];
            var field = Fields.FirstOrDefault(f => f.Path == path);
            if (field is null) OtherErrors.Add(error);
            else if (field.Kind == AgentSettingKind.Records && RecordError(field, item) is { } where)
                field.Errors.Add($"{where}: {error[(colon + 2)..]}");
            else field.Errors.Add(error[(colon + 2)..]);
        }
    }

    /// <summary>
    /// What changed from <paramref name="before"/> (null: nothing saved) to <paramref name="after"/>, one entry per
    /// setting in path order. Secret values are never known, so a changed secret shows as changed.
    /// </summary>
    public static List<AgentSettingChange> Diff(AgentConfigurationVersionDTO? before, AgentConfigurationVersionDTO after)
    {
        var old = Flatten(before?.Values ?? []);
        var now = Flatten(after.Values);
        var changes = old.Keys.Union(now.Keys).Order(StringComparer.Ordinal)
            .Where(path => old.GetValueOrDefault(path) != now.GetValueOrDefault(path))
            .Select(path => new AgentSettingChange(path, old.GetValueOrDefault(path), now.GetValueOrDefault(path))).ToList();
        foreach (var path in after.ChangedSecretKeys)
        {
            var wasSet = before?.SecretKeys.Contains(path) == true;
            var isSet = after.SecretKeys.Contains(path);
            changes.Add(new(path, wasSet ? "•••" : null, isSet ? (wasSet ? "••• (changed)" : "••• (set)") : null));
        }
        return changes.OrderBy(change => change.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>Every value of a version as <c>section.key</c> or <c>section.group.key</c> to its JSON (strings quoted, so <c>"null"</c> differs from null).</summary>
    public static Dictionary<string, string> Flatten(Dictionary<string, JsonElement> values)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (section, value) in values) Flatten(result, section, value);
        return result;
    }

    private static void Flatten(Dictionary<string, string> result, string path, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject()) Flatten(result, $"{path}.{property.Name}", property.Value);
            return;
        }
        if (IsRecordList(value))
        {
            // Lists of records compare record by record: list[0].host, list[1].port, ...
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                var itemPath = $"{path}[{index++}]";
                // An empty record still shows, so adding or removing one is a change.
                if (item.ValueKind == JsonValueKind.Object && !item.EnumerateObject().Any()) result[itemPath] = "{}";
                else Flatten(result, itemPath, item);
            }
            return;
        }
        result[path] = value.GetRawText();
    }

    /// <summary>Whether <paramref name="value"/> is a list holding a record (an object).</summary>
    public static bool IsRecordList(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object);

    private void AddFields(string section, string? group, JsonElement schema)
    {
        if (!schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object) return;
        var required = schema.TryGetProperty("required", out var names) && names.ValueKind == JsonValueKind.Array
            ? names.EnumerateArray().Select(n => n.GetString()).ToHashSet(StringComparer.Ordinal) : [];
        foreach (var property in properties.EnumerateObject())
        {
            var type = TypeOf(property.Value);
            if (type == "object")
            {
                // One level of groups (the dialect refuses deeper nesting).
                if (group is null)
                {
                    schemaGroups.Add((section, property.Name));
                    if (required.Contains(property.Name)) requiredGroups.Add((section, property.Name));
                    AddFields(section, property.Name, property.Value);
                }
                continue;
            }
            Fields.Add(CreateField(section, group, property.Name, property.Value, type, required.Contains(property.Name)));
        }
    }

    private static AgentSettingField CreateField(string section, string? group, string key, JsonElement schema, string? type, bool required)
    {
        var kind = KindOf(schema, type);
        var hasItems = kind is (AgentSettingKind.List or AgentSettingKind.Records) && schema.TryGetProperty("items", out _);
        var items = hasItems ? schema.GetProperty("items") : default;
        var itemKind = kind == AgentSettingKind.List && hasItems ? KindOf(items, TypeOf(items)) : AgentSettingKind.Text;
        var scalars = kind == AgentSettingKind.List && hasItems ? items : schema;
        var columns = new List<AgentSettingField>();
        if (kind == AgentSettingKind.Records && items.TryGetProperty("properties", out var itemProperties) && itemProperties.ValueKind == JsonValueKind.Object)
        {
            var itemRequired = items.TryGetProperty("required", out var names) && names.ValueKind == JsonValueKind.Array
                ? names.EnumerateArray().Select(n => n.GetString()).ToHashSet(StringComparer.Ordinal) : [];
            columns.AddRange(itemProperties.EnumerateObject()
                .Select(p => CreateField(section, group, p.Name, p.Value, TypeOf(p.Value), itemRequired.Contains(p.Name)))
                .Where(c => c.Kind is not (AgentSettingKind.List or AgentSettingKind.Records))
                .OrderBy(c => c.Order).ThenBy(c => c.Key, StringComparer.Ordinal));
        }
        return new AgentSettingField
        {
            Section = section,
            Group = group,
            Key = key,
            Title = Text(schema, "title") ?? key,
            Description = Text(schema, "description"),
            Order = schema.TryGetProperty(OrderKeyword, out var order) && order.TryGetInt32(out var o) ? o : int.MaxValue,
            Kind = kind,
            ItemKind = itemKind,
            Required = required,
            Secret = IsTrue(schema, SecretKeyword),
            Restart = IsTrue(schema, RestartKeyword),
            Default = kind != AgentSettingKind.Records && schema.TryGetProperty("default", out var defaultValue) && defaultValue.ValueKind != JsonValueKind.Null
                ? (defaultValue.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", defaultValue.EnumerateArray().Select(Scalar))
                    : Scalar(defaultValue))
                : null,
            Choices = EnumOf(scalars),
            ChoiceValues = ChoiceValuesOf(scalars),
            Limits = kind == AgentSettingKind.Records ? CountLimitsOf(schema) : LimitsOf(scalars),
            Columns = columns
        };
    }

    private static void LoadRows(AgentSettingField field, JsonElement? value)
    {
        field.Rows.Clear();
        if (value is not { ValueKind: JsonValueKind.Array } list) return;
        foreach (var item in list.EnumerateArray())
        {
            field.AddRow();
            if (item.ValueKind != JsonValueKind.Object) continue;
            foreach (var column in field.Columns)
                if (item.TryGetProperty(column.Key, out var cell)) field.Rows[^1].Load(column.Key, cell, ToText(column, cell));
        }
    }

    /// <summary>The edited records as a JSON list; empty cells are left out, so the agent uses the item's default.</summary>
    private static JsonArray? ParseRows(AgentSettingField field)
    {
        var array = new JsonArray();
        for (var index = 0; index < field.Rows.Count; index++)
        {
            var record = new JsonObject();
            foreach (var column in field.Columns)
            {
                if (field.Rows[index].Untouched(column.Key) is { } untouched)
                {
                    record[column.Key] = JsonNode.Parse(untouched.GetRawText());
                    continue;
                }
                var text = field.Rows[index][column.Key];
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (column.Required) field.Errors.Add($"{RowName(index, column)}: a value is required.");
                    continue;
                }
                column.Errors.Clear();
                var node = ParseScalar(column, column.Kind, text);
                foreach (var error in column.Errors) field.Errors.Add($"{RowName(index, column)}: {error}");
                column.Errors.Clear();
                record[column.Key] = node;
            }
            if (record.Count == 0)
                field.Errors.Add($"Row {index + 1}: set at least one setting, or remove the entry.");
            array.Add(record);
        }
        return field.Errors.Count > 0 ? null : array;
    }

    private static string RowName(int index, AgentSettingField column) => $"Row {index + 1}, {column.Title}";

    /// <summary>Where a Timing error inside a list of records points (<c>[0].host</c>), as Row 1, Host; null when it names no record.</summary>
    private static string? RecordError(AgentSettingField field, string item)
    {
        var match = System.Text.RegularExpressions.Regex.Match(item, @"^\[(\d+)\](?:\.(.+))?$");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var index)) return null;
        if (!match.Groups[2].Success) return $"Row {index + 1}";
        var column = field.Columns.FirstOrDefault(c => c.Key == match.Groups[2].Value);
        return $"Row {index + 1}, {column?.Title ?? match.Groups[2].Value}";
    }

    private static JsonElement? Find(Dictionary<string, JsonElement> values, AgentSettingField field)
    {
        if (!values.TryGetValue(field.Section, out var section) || section.ValueKind != JsonValueKind.Object) return null;
        if (field.Group is { } group)
        {
            if (!section.TryGetProperty(group, out var groupValue) || groupValue.ValueKind != JsonValueKind.Object) return null;
            section = groupValue;
        }
        return section.TryGetProperty(field.Key, out var value) ? value.Clone() : null;
    }

    private static string ToText(AgentSettingField field, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => "",
        JsonValueKind.Array when field.Kind == AgentSettingKind.List => string.Join("\n", value.EnumerateArray().Select(Scalar)),
        _ => Scalar(value)
    };

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText()
    };

    private static JsonNode? Parse(AgentSettingField field)
    {
        if (field.Kind != AgentSettingKind.List) return ParseScalar(field, field.Kind, field.Value);
        var array = new JsonArray();
        foreach (var line in field.Value.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0))
            array.Add(ParseScalar(field, field.ItemKind, line));
        return field.Errors.Count > 0 ? null : array;
    }

    /// <summary>Text, URIs and choices are kept exactly as typed; numbers, switches, durations and times are trimmed.</summary>
    private static JsonNode? ParseScalar(AgentSettingField field, AgentSettingKind kind, string value)
    {
        var text = kind is AgentSettingKind.Text or AgentSettingKind.Uri or AgentSettingKind.Choice ? value : value.Trim();
        switch (kind)
        {
            case AgentSettingKind.Integer:
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) return JsonValue.Create(whole);
                field.Errors.Add($"{text}: enter a whole number.");
                return null;
            case AgentSettingKind.Number:
                if (decimal.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return JsonValue.Create(number);
                field.Errors.Add($"{text}: enter a number.");
                return null;
            case AgentSettingKind.Boolean:
                if (bool.TryParse(text, out var flag)) return JsonValue.Create(flag);
                field.Errors.Add($"{text}: choose on or off.");
                return null;
            case AgentSettingKind.Duration:
                if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span)) return JsonValue.Create(span.ToString("c", CultureInfo.InvariantCulture));
                field.Errors.Add($"{text}: enter a duration as hh:mm:ss, or d.hh:mm:ss.");
                return null;
            case AgentSettingKind.DateTime:
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var instant))
                    return JsonValue.Create(instant.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
                field.Errors.Add($"{text}: enter a UTC date and time as yyyy-MM-ddTHH:mm:ssZ.");
                return null;
            case AgentSettingKind.Choice when field.Choices.Count > 0 && !field.Choices.Contains(text):
                field.Errors.Add($"{text}: choose one of {string.Join(", ", field.Choices)}.");
                return null;
            case AgentSettingKind.Choice when field.ChoiceValues.TryGetValue(text, out var choice):
                return JsonNode.Parse(choice.GetRawText());
            default:
                return JsonValue.Create(text);
        }
    }

    private static AgentSettingKind KindOf(JsonElement schema, string? type)
    {
        if (schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array) return AgentSettingKind.Choice;
        var format = Text(schema, "format");
        return type switch
        {
            "integer" => AgentSettingKind.Integer,
            "number" => AgentSettingKind.Number,
            "boolean" => AgentSettingKind.Boolean,
            "array" when schema.TryGetProperty("items", out var items) && TypeOf(items) == "object" => AgentSettingKind.Records,
            "array" => AgentSettingKind.List,
            "string" when format == "date-time" => AgentSettingKind.DateTime,
            "string" when format == "time-span" => AgentSettingKind.Duration,
            "string" when format == "uri" => AgentSettingKind.Uri,
            _ => AgentSettingKind.Text
        };
    }

    /// <summary>The non-null type of a schema; <c>["string", "null"]</c> is <c>string</c>.</summary>
    private static string? TypeOf(JsonElement schema)
    {
        if (!schema.TryGetProperty("type", out var type)) return null;
        if (type.ValueKind == JsonValueKind.String) return type.GetString();
        return type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Select(t => t.GetString()).FirstOrDefault(t => t != "null")
            : null;
    }

    private static Dictionary<string, JsonElement> ChoiceValuesOf(JsonElement schema)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array)
            foreach (var option in options.EnumerateArray().Where(o => o.ValueKind != JsonValueKind.Null))
                values.TryAdd(Scalar(option), option.Clone());
        return values;
    }

    private static List<string> EnumOf(JsonElement schema) =>
        schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array
            ? options.EnumerateArray().Where(o => o.ValueKind != JsonValueKind.Null).Select(Scalar).ToList()
            : [];

    private static string? CountLimitsOf(JsonElement schema)
    {
        var parts = new List<string>();
        if (schema.TryGetProperty("minItems", out var min)) parts.Add($"min {min.GetRawText()}");
        if (schema.TryGetProperty("maxItems", out var max)) parts.Add($"max {max.GetRawText()}");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static string? LimitsOf(JsonElement schema)
    {
        var parts = new List<string>();
        if (schema.TryGetProperty("minimum", out var min)) parts.Add($"≥ {min.GetRawText()}");
        if (schema.TryGetProperty("exclusiveMinimum", out var above)) parts.Add($"> {above.GetRawText()}");
        if (schema.TryGetProperty("maximum", out var max)) parts.Add($"≤ {max.GetRawText()}");
        if (schema.TryGetProperty("exclusiveMaximum", out var below)) parts.Add($"< {below.GetRawText()}");
        if (schema.TryGetProperty("minLength", out var minLength)) parts.Add($"min {minLength.GetRawText()} chars");
        if (schema.TryGetProperty("maxLength", out var maxLength)) parts.Add($"max {maxLength.GetRawText()} chars");
        if (Text(schema, "pattern") is { } pattern) parts.Add(pattern);
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static string? Text(JsonElement schema, string keyword) =>
        schema.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsTrue(JsonElement schema, string keyword) =>
        schema.TryGetProperty(keyword, out var value) && value.ValueKind == JsonValueKind.True;
}
