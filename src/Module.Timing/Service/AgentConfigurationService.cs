using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SlimMessageBus;
using VeloTime.Agent.Interface;
using VeloTime.Agent.Interface.Messages.Control;
using VeloTime.Module.Common;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Storage;

namespace VeloTime.Module.Timing.Service;

/// <summary>A schema report or a save that does not validate; <see cref="Errors"/> are <c>section.key: message</c>.</summary>
public sealed class AgentConfigurationValidationException(IReadOnlyList<string> errors)
    : Exception("The agent configuration is not valid: " + string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>
/// Remote agent configuration (docs/agent-remote-configuration-plan.md): schemas agents report, versions administrators
/// save, the configuration an agent fetches and the status it reports back.
/// </summary>
public sealed class AgentConfigurationService(TimingDbContext storage, AgentSecretProtector secrets, IMessageBus? messageBus = null,
    TimeProvider? timeProvider = null, ILogger<AgentConfigurationService>? logger = null)
{
    private const int MaxListItems = 50;
    private const int MaxListItemLength = 500;
    private const int MaxSecretLength = 4096;
    private const int MaxValuesBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<AgentConfigurationService>.Instance;

    private DateTime Now => PassingTime.Normalize(_time.GetUtcNow().UtcDateTime);

    /// <summary>
    /// Stores the agent's schema report (once per agent type and content) and points the installation at it. Throws
    /// <see cref="AgentConfigurationValidationException"/> when a section is outside the supported subset.
    /// </summary>
    public async Task ReportSchemaAsync(Guid installationId, AgentConfigurationSchemaReportV1 report, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(report.AgentType) || report.AgentType.Length > 64) errors.Add("agentType: 1 to 64 characters.");
        if (string.IsNullOrWhiteSpace(report.AgentVersion) || report.AgentVersion.Length > 128) errors.Add("agentVersion: 1 to 128 characters.");
        if (report.Sections is null || report.Sections.Count == 0) errors.Add("sections: at least one section.");
        foreach (var (section, schema) in report.Sections ?? [])
            errors.AddRange(AgentConfigurationSchemaValidator.CheckSchema(section, schema));
        var sectionsJson = JsonSerializer.Serialize(new SortedDictionary<string, JsonElement>(report.Sections ?? [], StringComparer.Ordinal), Json);
        if (Encoding.UTF8.GetByteCount(sectionsJson) > AgentConfiguration.MaxSchemaReportBytes)
            errors.Add($"sections: larger than {AgentConfiguration.MaxSchemaReportBytes} bytes.");
        if (errors.Count > 0) throw new AgentConfigurationValidationException(errors);

        var agentType = report.AgentType.Trim();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sectionsJson)));
        var now = Now;
        var schemaId = await storage.Set<AgentConfigurationSchema>()
            .Where(s => s.AgentType == agentType && s.ContentHash == hash).Select(s => (Guid?)s.Id).SingleOrDefaultAsync(cancellationToken);
        if (schemaId is { } existing)
        {
            await storage.Set<AgentConfigurationSchema>().Where(s => s.Id == existing)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.ReportedAt, now), cancellationToken);
        }
        else
        {
            var schema = new AgentConfigurationSchema
            {
                Id = Guid.CreateVersion7(),
                AgentType = agentType,
                ContentHash = hash,
                AgentVersion = report.AgentVersion.Trim(),
                SectionsJson = sectionsJson,
                ReportedAt = now
            };
            storage.Add(schema);
            try
            {
                await storage.SaveChangesAsync(cancellationToken);
                schemaId = schema.Id;
            }
            catch (DbUpdateException)
            {
                // Another agent of the same type and version reported it at the same moment.
                storage.Entry(schema).State = EntityState.Detached;
                schemaId = await storage.Set<AgentConfigurationSchema>()
                    .Where(s => s.AgentType == agentType && s.ContentHash == hash).Select(s => s.Id).SingleAsync(cancellationToken);
            }
        }
        await storage.Set<Installation>().Where(i => i.Id == installationId)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.ConfigurationSchemaId, schemaId), cancellationToken);
        _logger.LogInformation("Installation {InstallationId} reported configuration schema {SchemaId} ({AgentType} {AgentVersion}).",
            installationId, schemaId, agentType, report.AgentVersion);
    }

    /// <summary>The latest version for the agent itself, with secret values in clear; version 0 and no sections before the first save.</summary>
    public async Task<AgentConfigurationV1> GetForAgentAsync(Guid installationId, CancellationToken cancellationToken)
    {
        // A save writes the version and its secrets in one transaction. Reading the secrets between two reads of the
        // latest version number that agree means they belong to that version; otherwise a save came in between, so read again.
        AgentConfigurationVersion? current;
        List<AgentConfigurationSecret> stored;
        var attempts = 0;
        while (true)
        {
            current = await LatestAsync(installationId, cancellationToken);
            if (current is null) return new AgentConfigurationV1 { Version = 0, Sections = [] };
            stored = await storage.Set<AgentConfigurationSecret>().AsNoTracking()
                .Where(s => s.InstallationId == installationId).ToListAsync(cancellationToken);
            var latest = await storage.Set<AgentConfigurationVersion>().Where(v => v.InstallationId == installationId)
                .MaxAsync(v => (int?)v.Version, cancellationToken);
            if (latest == current.Version) break;
            if (++attempts == 5) throw new AgentSecretStorageUnavailableException("The configuration changed while it was read. Retry.");
        }
        var values = JsonNode.Parse(current.ValuesJson)!.AsObject();
        foreach (var secret in stored.Where(s => current.SecretKeys.Contains(s.Path)))
            SetPath(values, secret.Path, JsonValue.Create(secrets.Unprotect(installationId, secret.Path, secret.Ciphertext)));
        return new AgentConfigurationV1
        {
            Version = current.Version,
            Sections = values.ToDictionary(section => section.Key, section => JsonSerializer.SerializeToElement(section.Value, Json))
        };
    }

    /// <summary>Records the agent's report on a configuration version.</summary>
    public async Task ReportStatusAsync(Guid installationId, AgentConfigurationStatusV1 report, CancellationToken cancellationToken)
    {
        if (!AgentConfiguration.States.All.Contains(report.State) || report.Version < 0)
            throw new AgentConfigurationValidationException([$"state: one of {string.Join(", ", AgentConfiguration.States.All)}, version 0 or more."]);
        var now = Now;
        var status = await storage.Set<AgentConfigurationStatus>().SingleOrDefaultAsync(s => s.InstallationId == installationId, cancellationToken);
        if (status is null)
        {
            status = new AgentConfigurationStatus { InstallationId = installationId, State = report.State };
            storage.Add(status);
        }
        status.Version = report.Version;
        status.State = report.State;
        status.Errors = Bounded(report.Errors);
        status.LocalOverrides = Bounded(report.LocalOverrides);
        status.ReportedAt = now;
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (storage.Entry(status).State == EntityState.Added)
        {
            // A concurrent first report won; this one is as recent, so write it over.
            storage.Entry(status).State = EntityState.Detached;
            await storage.Set<AgentConfigurationStatus>().Where(s => s.InstallationId == installationId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Version, report.Version).SetProperty(s => s.State, report.State)
                    .SetProperty(s => s.Errors, Bounded(report.Errors)).SetProperty(s => s.LocalOverrides, Bounded(report.LocalOverrides))
                    .SetProperty(s => s.ReportedAt, now), cancellationToken);
        }
        var log = report.State == AgentConfiguration.States.Rejected ? LogLevel.Warning : LogLevel.Information;
        _logger.Log(log, "Agent of installation {InstallationId} reports configuration version {Version}: {State}.", installationId, report.Version, report.State);
    }

    private static List<string> Bounded(List<string>? items) =>
        (items ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).Take(MaxListItems)
            .Select(item => item.Length > MaxListItemLength ? item[..MaxListItemLength] : item).ToList();

    /// <summary>The configuration as Admin sees it. Throws <see cref="KeyNotFoundException"/> for an unknown installation.</summary>
    public async Task<AgentConfigurationDTO> GetAsync(Guid installationId, CancellationToken cancellationToken)
    {
        var installation = await storage.Set<Installation>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        var schema = await SchemaForAsync(installation, cancellationToken);
        var current = await LatestAsync(installationId, cancellationToken);
        var status = await storage.Set<AgentConfigurationStatus>().AsNoTracking().SingleOrDefaultAsync(s => s.InstallationId == installationId, cancellationToken);
        var problems = new List<string>();
        if (schema is not null && current is not null)
        {
            var sections = Sections(schema);
            var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(current.ValuesJson, Json) ?? [];
            var kept = current.SecretKeys.Where(path => IsSecret(sections, path)).ToHashSet(StringComparer.Ordinal);
            List<(string, string)> keptValues = [];
            try
            {
                keptValues = await ReadSecretsAsync(installationId, kept, cancellationToken);
            }
            catch (AgentSecretStorageUnavailableException exception)
            {
                problems.Add($"Secret settings could not be checked: {exception.Message}");
            }
            problems.AddRange(Check(sections, WithSecrets(values, keptValues), kept));
            problems.AddRange(PlainTextSecrets(sections, current.ValuesJson)
                .Select(path => $"{path}: now a secret setting but saved in plain text; set it again as a secret."));
            problems.AddRange(current.SecretKeys.Where(path => !IsSecret(sections, path))
                .Select(path => $"{path}: no longer a secret setting of this agent; the next save removes it."));
        }
        return new AgentConfigurationDTO
        {
            InstallationId = installationId,
            Schema = schema is null ? null : new AgentConfigurationSchemaDTO
            {
                Id = schema.Id,
                AgentType = schema.AgentType,
                AgentVersion = schema.AgentVersion,
                ReportedAtUtc = schema.ReportedAt,
                ReportedByThisAgent = schema.Id == installation.ConfigurationSchemaId,
                Sections = Sections(schema)
            },
            Current = current is null ? null : ToDto(current, schema is null ? null : Sections(schema)),
            Status = status is null ? null : new AgentConfigurationStatusDTO
            {
                Version = status.Version,
                State = status.State,
                Errors = status.Errors,
                LocalOverrides = status.LocalOverrides,
                ReportedAtUtc = status.ReportedAt
            },
            Problems = problems,
            SecretStorageConfigured = secrets.IsConfigured,
            AgentNotifiedOnSave = (installation.ControlProtocolVersion ?? 0) >= AgentConfiguration.MinimumProtocolVersion
        };
    }

    /// <summary>The agent types that reported settings, by name, so an installation can expect one before its agent reports.</summary>
    public Task<List<string>> ListAgentTypesAsync(CancellationToken cancellationToken) =>
        storage.Set<AgentConfigurationSchema>().AsNoTracking().Select(s => s.AgentType).Distinct().OrderBy(t => t)
            .ToListAsync(cancellationToken);

    /// <summary>Saved versions, newest first.</summary>
    public async Task<List<AgentConfigurationVersionDTO>> ListVersionsAsync(Guid installationId, int limit, CancellationToken cancellationToken)
    {
        var installation = await storage.Set<Installation>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        var schema = await SchemaForAsync(installation, cancellationToken);
        var sections = schema is null ? null : Sections(schema);
        var versions = await storage.Set<AgentConfigurationVersion>().AsNoTracking()
            .Where(v => v.InstallationId == installationId).OrderByDescending(v => v.Version)
            .Take(Math.Clamp(limit, 1, 200)).ToListAsync(cancellationToken);
        return versions.Select(version => ToDto(version, sections)).ToList();
    }

    /// <summary>
    /// Saves the next version after checking it against the schema, stores secret changes encrypted and tells the agent.
    /// Throws <see cref="KeyNotFoundException"/>, <see cref="AdministrationConflictException"/> (no schema, or another
    /// save came first), <see cref="AgentConfigurationValidationException"/> or <see cref="AgentSecretStorageUnavailableException"/>.
    /// </summary>
    public async Task<AgentConfigurationVersionDTO> SaveAsync(Guid installationId, SaveAgentConfigurationRequest request, Guid? userId,
        CancellationToken cancellationToken)
    {
        var installation = await storage.Set<Installation>().AsNoTracking().SingleOrDefaultAsync(i => i.Id == installationId, cancellationToken)
            ?? throw new KeyNotFoundException();
        var schema = await SchemaForAsync(installation, cancellationToken)
            ?? throw new AdministrationConflictException("No agent of this type has reported its settings yet. Start the agent once.");
        var sections = Sections(schema);
        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        var errors = new List<string>();
        if (comment is { Length: > 500 }) errors.Add("comment: at most 500 characters.");

        var current = await LatestAsync(installationId, cancellationToken);
        if ((current?.Version ?? 0) != request.ExpectedVersion)
            throw new AdministrationConflictException($"The configuration changed since it was opened (now version {current?.Version ?? 0}). Reload it.");

        // Values may not carry secrets; secret changes come separately, and must name secret settings.
        var values = new Dictionary<string, JsonElement>(request.Values ?? [], StringComparer.Ordinal);
        foreach (var (section, sectionValues) in values)
        {
            if (!sections.TryGetValue(section, out var sectionSchema))
            {
                errors.Add($"{section}: unknown section.");
                continue;
            }
            if (sectionValues.ValueKind != JsonValueKind.Object) continue;
            foreach (var key in AgentConfigurationSchemaValidator.SecretKeys(sectionSchema))
                if (HasPath(sectionValues, key)) errors.Add($"{section}.{key}: secret settings are changed under secrets, not values.");
        }
        var previousSecrets = current?.SecretKeys ?? [];
        // Null for a secret to clear. Secrets the schema no longer has can only be cleared, and are cleared on every save.
        var secretChanges = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, value) in request.Secrets ?? [])
        {
            if (!IsSecret(sections, path))
                errors.Add($"{path}: not a secret setting.");
            else if (value is null)
                errors.Add($"{path}: give a value, or list it under clearSecrets.");
            else if (value.Length > MaxSecretLength)
                errors.Add($"{path}: at most {MaxSecretLength} characters.");
            else
                secretChanges[path] = value;
        }
        foreach (var path in request.ClearSecrets ?? [])
        {
            if (secretChanges.ContainsKey(path))
                errors.Add($"{path}: both set and cleared.");
            else if (!IsSecret(sections, path) && !previousSecrets.Contains(path))
                errors.Add($"{path}: not a secret setting.");
            else
                secretChanges[path] = null;
        }
        foreach (var obsolete in previousSecrets.Where(path => !IsSecret(sections, path)))
            secretChanges[obsolete] = null;
        if (errors.Count > 0) throw new AgentConfigurationValidationException(errors);

        // Secrets that stay: set before and neither changed nor cleared now. New and kept secrets are checked with the
        // values against the current schema, so a schema upgrade that tightens a secret makes the save ask for a new value.
        var kept = previousSecrets.Where(path => !secretChanges.ContainsKey(path)).ToHashSet(StringComparer.Ordinal);
        var keptValues = await ReadSecretsAsync(installationId, kept, cancellationToken);
        errors.AddRange(Check(sections, WithSecrets(values,
            secretChanges.Where(change => change.Value is not null).Select(change => (change.Key, change.Value!)).Concat(keptValues)), kept));
        var valuesJson = JsonSerializer.Serialize(new SortedDictionary<string, JsonElement>(values, StringComparer.Ordinal), Json);
        if (Encoding.UTF8.GetByteCount(valuesJson) > MaxValuesBytes) errors.Add($"values: larger than {MaxValuesBytes} bytes.");
        if (errors.Count > 0) throw new AgentConfigurationValidationException(errors);
        if (secretChanges.Values.Any(value => value is not null) && !secrets.IsConfigured)
            throw new AgentSecretStorageUnavailableException($"Secret settings cannot be stored until {AgentSecretProtector.KeySetting} is set on the Timing API.");

        var now = Now;
        var set = secretChanges.Where(change => change.Value is not null).Select(change => change.Key).ToList();
        var version = new AgentConfigurationVersion
        {
            Id = Guid.CreateVersion7(),
            InstallationId = installationId,
            Version = (current?.Version ?? 0) + 1,
            ValuesJson = valuesJson,
            SecretKeys = kept.Concat(set).Order(StringComparer.Ordinal).ToList(),
            ChangedSecretKeys = secretChanges.Keys.Where(path => secretChanges[path] is not null || previousSecrets.Contains(path))
                .Order(StringComparer.Ordinal).ToList(),
            SchemaId = schema.Id,
            CreatedByUserId = userId,
            CreatedAt = now,
            Comment = comment
        };

        await using var transaction = await storage.Database.BeginTransactionAsync(cancellationToken);
        storage.Add(version);
        foreach (var (path, value) in secretChanges)
        {
            var existing = await storage.Set<AgentConfigurationSecret>()
                .SingleOrDefaultAsync(s => s.InstallationId == installationId && s.Path == path, cancellationToken);
            if (value is null)
            {
                if (existing is not null) storage.Remove(existing);
                continue;
            }
            var ciphertext = secrets.Protect(installationId, path, value);
            if (existing is null)
                storage.Add(new AgentConfigurationSecret { InstallationId = installationId, Path = path, Ciphertext = ciphertext, UpdatedAt = now, UpdatedByUserId = userId });
            else
            {
                existing.Ciphertext = ciphertext;
                existing.UpdatedAt = now;
                existing.UpdatedByUserId = userId;
            }
        }
        if (messageBus is not null && (installation.ControlProtocolVersion ?? 0) >= AgentConfiguration.MinimumProtocolVersion)
            await messageBus.Publish(new ConfigurationChangedV1(Guid.CreateVersion7(), installation.AgentId, version.Version), cancellationToken: cancellationToken);
        try
        {
            await storage.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            throw new AdministrationConflictException("Another save of this configuration came first. Reload it.");
        }
        await transaction.CommitAsync(cancellationToken);
        _logger.LogInformation("Saved configuration version {Version} for agent {AgentId}; secrets changed: {Secrets}.",
            version.Version, installation.AgentId, version.ChangedSecretKeys);
        return ToDto(version, sections);
    }

    /// <summary>
    /// The schema to edit against: the one this installation's agent reported, else the latest reported by any agent of
    /// the type it last reported in its capabilities.
    /// </summary>
    private async Task<AgentConfigurationSchema?> SchemaForAsync(Installation installation, CancellationToken cancellationToken)
    {
        var schemas = storage.Set<AgentConfigurationSchema>().AsNoTracking();
        if (installation.ConfigurationSchemaId is { } id)
            return await schemas.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (string.IsNullOrWhiteSpace(installation.AgentType)) return null;
        return await schemas.Where(s => s.AgentType == installation.AgentType)
            .OrderByDescending(s => s.ReportedAt).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Whether <paramref name="path"/> (<c>section.key</c>) is a secret setting in <paramref name="sections"/>.</summary>
    private static bool IsSecret(Dictionary<string, JsonElement> sections, string path)
    {
        var dot = path.IndexOf('.');
        return dot > 0 && sections.TryGetValue(path[..dot], out var schema) && AgentConfigurationSchemaValidator.IsSecret(schema, path[(dot + 1)..]);
    }

    private Task<AgentConfigurationVersion?> LatestAsync(Guid installationId, CancellationToken cancellationToken) =>
        storage.Set<AgentConfigurationVersion>().AsNoTracking().Where(v => v.InstallationId == installationId)
            .OrderByDescending(v => v.Version).FirstOrDefaultAsync(cancellationToken);

    private static Dictionary<string, JsonElement> Sections(AgentConfigurationSchema schema) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(schema.SectionsJson, Json) ?? [];

    /// <summary>Checks every section; <paramref name="keptSecrets"/> are <c>section.key</c> paths.</summary>
    private static List<string> Check(Dictionary<string, JsonElement> sections, Dictionary<string, JsonElement> values, IReadOnlySet<string> keptSecrets)
    {
        var errors = new List<string>();
        foreach (var section in values.Keys.Where(section => !sections.ContainsKey(section)))
            errors.Add($"{section}: unknown section.");
        foreach (var (section, schema) in sections)
        {
            var prefix = section + ".";
            var kept = keptSecrets.Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(path => path[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
            errors.AddRange(AgentConfigurationSchemaValidator.CheckValues(section, schema, values.GetValueOrDefault(section), kept));
        }
        return errors;
    }

    private static bool HasPath(JsonElement values, string key)
    {
        var current = values;
        foreach (var part in key.Split('.'))
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current)) return false;
        return true;
    }

    /// <summary>Sets <paramref name="path"/> (<c>section.key</c> on the whole configuration, <c>key</c> or <c>group.key</c> in a section).</summary>
    /// <summary>The decrypted values of <paramref name="paths"/>, for validation only; never returned to Admin.</summary>
    private async Task<List<(string Path, string Value)>> ReadSecretsAsync(Guid installationId, IReadOnlySet<string> paths, CancellationToken cancellationToken)
    {
        if (paths.Count == 0) return [];
        var stored = await storage.Set<AgentConfigurationSecret>().AsNoTracking()
            .Where(s => s.InstallationId == installationId).ToListAsync(cancellationToken);
        return stored.Where(s => paths.Contains(s.Path))
            .Select(s => (s.Path, secrets.Unprotect(installationId, s.Path, s.Ciphertext))).ToList();
    }

    /// <summary>
    /// <paramref name="values"/> with the secrets filled in, for validation. Only missing groups are created: a section or
    /// group given as something other than an object is left as it is, so validation reports it.
    /// </summary>
    private static Dictionary<string, JsonElement> WithSecrets(Dictionary<string, JsonElement> values, IEnumerable<(string Path, string Value)> secretValues)
    {
        var nodes = values.ToDictionary(pair => pair.Key, pair => JsonNode.Parse(pair.Value.GetRawText()), StringComparer.Ordinal);
        foreach (var (path, value) in secretValues)
        {
            var parts = path.Split('.');
            // Only absent keys get a new object; an explicit null stays, so validation rejects it.
            if (!nodes.TryGetValue(parts[0], out var node))
                nodes[parts[0]] = node = new JsonObject();
            if (node is not JsonObject current) continue;
            var blocked = false;
            foreach (var part in parts[1..^1])
            {
                if (!current.ContainsKey(part)) current[part] = new JsonObject();
                if (current[part] is not JsonObject next)
                {
                    blocked = true;
                    break;
                }
                current = next;
            }
            if (!blocked) current[parts[^1]] = JsonValue.Create(value);
        }
        return nodes.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value, Json), StringComparer.Ordinal);
    }

    private static void SetPath(JsonObject root, string path, JsonNode? value)
    {
        var parts = path.Split('.');
        var current = root;
        foreach (var part in parts[..^1])
        {
            if (current[part] is not JsonObject next)
                current[part] = next = new JsonObject();
            current = next;
        }
        current[parts[^1]] = value;
    }

    /// <summary>
    /// Paths in <paramref name="valuesJson"/> that <paramref name="sections"/> mark secret: settings saved in plain text
    /// before an agent upgrade made them secret.
    /// </summary>
    private static List<string> PlainTextSecrets(Dictionary<string, JsonElement>? sections, string valuesJson)
    {
        if (sections is null) return [];
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(valuesJson, Json) ?? [];
        return values.Where(section => section.Value.ValueKind == JsonValueKind.Object && sections.ContainsKey(section.Key))
            .SelectMany(section => AgentConfigurationSchemaValidator.SecretKeys(sections[section.Key])
                .Where(key => HasPath(section.Value, key)).Select(key => $"{section.Key}.{key}"))
            .Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A version for Admin: settings the current schema marks secret are never shown, even if saved in plain text.</summary>
    private static AgentConfigurationVersionDTO ToDto(AgentConfigurationVersion version, Dictionary<string, JsonElement>? sections)
    {
        var values = JsonNode.Parse(version.ValuesJson)?.AsObject() ?? new JsonObject();
        foreach (var path in PlainTextSecrets(sections, version.ValuesJson))
        {
            var parts = path.Split('.');
            var parent = values;
            foreach (var part in parts[..^1]) parent = parent[part]!.AsObject();
            parent.Remove(parts[^1]);
        }
        return new AgentConfigurationVersionDTO
        {
            Version = version.Version,
            Values = values.ToDictionary(pair => pair.Key, pair => JsonSerializer.SerializeToElement(pair.Value, Json)),
            SecretKeys = version.SecretKeys,
            ChangedSecretKeys = version.ChangedSecretKeys,
            CreatedAtUtc = version.CreatedAt,
            CreatedByUserId = version.CreatedByUserId,
            Comment = version.Comment
        };
    }
}
