using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.WebUI.Mud.Client.Components;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The Configuration tab (docs/agent-remote-configuration-plan.md, phases 1 and 3).</summary>
public sealed class AgentConfigurationPanelTests
{
    [Fact]
    public async Task Panel_ShowsTheSavedVersionWithSecretsHiddenAndTheAgentsReport()
    {
        var configuration = new AgentConfigurationDTO
        {
            InstallationId = Guid.NewGuid(),
            Schema = new AgentConfigurationSchemaDTO
            {
                AgentType = "Legacy", AgentVersion = "2.9.0", ReportedAtUtc = DateTime.UtcNow, ReportedByThisAgent = true, Sections = []
            },
            Current = new AgentConfigurationVersionDTO
            {
                Version = 3,
                Values = new()
                {
                    ["legacy"] = JsonSerializer.SerializeToElement(new { trackSlug = "sola-arena", pageSize = 1000 }),
                    ["agent"] = JsonSerializer.SerializeToElement(new { replay = new { chunkSize = 500 } })
                },
                SecretKeys = ["legacy.connectionString"],
                CreatedAtUtc = DateTime.UtcNow,
                Comment = "Cut-over date"
            },
            Status = new AgentConfigurationStatusDTO
            {
                Version = 3, State = "Rejected", Errors = ["legacy.pageSize: too large"], LocalOverrides = ["legacy.trackSlug"], ReportedAtUtc = DateTime.UtcNow
            },
            Problems = ["legacy.mode: a value is required."],
            SecretStorageConfigured = false
        };
        var html = await Render(configuration);

        Assert.Contains("Agent Legacy, version 2.9.0", html);
        Assert.Contains("Rejected", html);
        Assert.Contains("legacy.pageSize: too large", html);
        Assert.Contains("Set locally on the agent, so the values here are not used: legacy.trackSlug", html);
        Assert.Contains("data-testid=\"agent-configuration-problems\"", html);
        Assert.Contains("data-testid=\"agent-configuration-no-secret-storage\"", html);
        Assert.Contains("Version 3, saved", html);
        Assert.Contains("Cut-over date", html);
        Assert.Contains("agent.replay.chunkSize", html);
        Assert.Contains("legacy.connectionString", html);
        Assert.Contains("Set (hidden)", html);
    }

    [Fact]
    public async Task Panel_ExplainsAnAgentThatHasNotReportedItsSettings()
    {
        var html = await Render(new AgentConfigurationDTO { InstallationId = Guid.NewGuid(), SecretStorageConfigured = true });

        Assert.Contains("data-testid=\"agent-configuration-no-schema\"", html);
        Assert.Contains("data-testid=\"agent-configuration-no-version\"", html);
        Assert.DoesNotContain("agent-configuration-no-secret-storage", html);
    }

    [Fact]
    public void Rows_FlattenGroupsAndListSecretsWithoutValues()
    {
        var rows = AgentConfigurationPanel.Rows(new AgentConfigurationVersionDTO
        {
            Values = new() { ["x2"] = JsonSerializer.SerializeToElement(new { host = "decoder", decoder = new { port = 3097, enabled = true } }) },
            SecretKeys = ["x2.password"]
        });

        Assert.Equal(["x2.decoder.enabled", "x2.decoder.port", "x2.host", "x2.password"], rows.Select(row => row.Path));
        Assert.Equal(["true", "3097", "decoder", ""], rows.Select(row => row.Value));
        Assert.True(rows[^1].Secret);
    }


    private static readonly JsonElement LegacySchema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "connectionString": { "type": "string", "title": "v1 database", "x-velotime-secret": true, "x-velotime-restart": true },
            "trackSlug": { "type": "string", "title": "Track", "pattern": "^[a-z0-9-]+$", "default": "sola-arena", "x-velotime-order": 1 },
            "cutoverUtc": { "type": ["string", "null"], "format": "date-time" },
            "pageSize": { "type": "integer", "minimum": 100, "maximum": 10000, "default": 1000 },
            "startupRetry": { "type": "string", "format": "time-span" },
            "profile": { "type": "string", "enum": ["Cycling", "Skating"] },
            "level": { "type": "integer", "enum": [1, 2, 3] },
            "flag": { "type": "boolean", "enum": [true, false] },
            "enabled": { "type": "boolean" },
            "hosts": { "type": "array", "items": { "type": "string" } },
            "source": {
              "type": "object",
              "properties": {
                "token": { "type": "string", "x-velotime-secret": true },
                "rate": { "type": "number" }
              }
            }
          },
          "required": ["trackSlug"]
        }
        """).RootElement.Clone();

    private static readonly JsonElement LibrarySchema = JsonDocument.Parse("""
        { "type": "object", "properties": { "replay": { "type": "object", "properties": { "chunkSize": { "type": "integer" } } } } }
        """).RootElement.Clone();

    private static AgentConfigurationSchemaDTO Schema() => new()
    {
        AgentType = "Legacy", AgentVersion = "2.9.0", ReportedAtUtc = DateTime.UtcNow, ReportedByThisAgent = true,
        Sections = new() { ["legacy"] = LegacySchema, ["agent"] = LibrarySchema }
    };

    private static AgentConfigurationVersionDTO Version(int number, object legacy, string[]? secrets = null, string[]? changed = null) => new()
    {
        Version = number,
        Values = new() { ["legacy"] = JsonSerializer.SerializeToElement(legacy) },
        SecretKeys = [.. secrets ?? []],
        ChangedSecretKeys = [.. changed ?? []],
        CreatedAtUtc = DateTime.UtcNow
    };

    [Fact]
    public void Form_ReadsTheSchemaIntoFieldsWithTheLibrarySectionLast()
    {
        var form = AgentConfigurationForm.From(Schema(), Version(2, new { trackSlug = "arena", pageSize = 500, hosts = new[] { "a", "b" }, source = new { rate = 1.5 } },
            secrets: ["legacy.connectionString"]));

        Assert.Equal(["legacy", "agent"], form.Sections);
        var fields = form.Fields.ToDictionary(f => f.Path);
        Assert.Equal("legacy.trackSlug", form.Fields.First(f => f.Section == "legacy").Path);
        Assert.Equal(AgentSettingKind.DateTime, fields["legacy.cutoverUtc"].Kind);
        Assert.Equal(AgentSettingKind.Duration, fields["legacy.startupRetry"].Kind);
        Assert.Equal(AgentSettingKind.Choice, fields["legacy.profile"].Kind);
        Assert.Equal(["Cycling", "Skating"], fields["legacy.profile"].Choices);
        Assert.Equal(JsonValueKind.Number, fields["legacy.level"].ChoiceValues["2"].ValueKind);
        Assert.Equal(JsonValueKind.True, fields["legacy.flag"].ChoiceValues["true"].ValueKind);
        Assert.Equal(AgentSettingKind.Boolean, fields["legacy.enabled"].Kind);
        Assert.Equal(AgentSettingKind.List, fields["legacy.hosts"].Kind);
        Assert.Equal("a\nb", fields["legacy.hosts"].Value);
        Assert.Equal("1.5", fields["legacy.source.rate"].Value);
        Assert.Equal("source", fields["legacy.source.rate"].Group);
        Assert.True(fields["legacy.trackSlug"].Required);
        Assert.Equal("sola-arena", fields["legacy.trackSlug"].Default);
        Assert.Equal("≥ 100, ≤ 10000", fields["legacy.pageSize"].Limits);
        Assert.True(fields["legacy.connectionString"].Secret);
        Assert.True(fields["legacy.connectionString"].Restart);
        Assert.True(fields["legacy.connectionString"].SecretSet);
        Assert.False(fields["legacy.source.token"].SecretSet);
        Assert.Equal("v1 database", fields["legacy.connectionString"].Title);
        Assert.Equal("agent.replay.chunkSize", fields["agent.replay.chunkSize"].Path);
    }

    [Fact]
    public void Form_BuildsTheSaveRequestWithTypedValuesAndSecretChanges()
    {
        var form = AgentConfigurationForm.From(Schema(), Version(3, new { trackSlug = "arena" }, secrets: ["legacy.connectionString"]));
        var fields = form.Fields.ToDictionary(f => f.Path);
        fields["legacy.pageSize"].Value = "2000";
        fields["legacy.cutoverUtc"].Value = "2026-07-01 12:00:00.25";
        fields["legacy.startupRetry"].Value = "0:0:30";
        fields["legacy.level"].Value = "2";
        fields["legacy.flag"].Value = "true";
        fields["legacy.enabled"].Value = "false";
        fields["legacy.hosts"].Value = "a\n\n b \n";
        fields["legacy.source.rate"].Value = "2,5";
        fields["agent.replay.chunkSize"].Value = "50";
        fields["legacy.connectionString"].SecretAction = AgentSecretAction.Clear;
        fields["legacy.source.token"].SecretAction = AgentSecretAction.Replace;
        fields["legacy.source.token"].SecretValue = "s3cret";
        form.Comment = "  New page size ";

        var request = form.ToRequest(3)!;

        Assert.Equal(3, request.ExpectedVersion);
        Assert.Equal("New page size", request.Comment);
        var legacy = request.Values["legacy"];
        Assert.Equal("arena", legacy.GetProperty("trackSlug").GetString());
        Assert.Equal(2000, legacy.GetProperty("pageSize").GetInt32());
        Assert.Equal("2026-07-01T12:00:00.25Z", legacy.GetProperty("cutoverUtc").GetString());
        Assert.Equal("00:00:30", legacy.GetProperty("startupRetry").GetString());
        Assert.Equal(JsonValueKind.Number, legacy.GetProperty("level").ValueKind);
        Assert.Equal(JsonValueKind.True, legacy.GetProperty("flag").ValueKind);
        Assert.False(legacy.GetProperty("enabled").GetBoolean());
        Assert.Equal(["a", " b "], legacy.GetProperty("hosts").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(2.5m, legacy.GetProperty("source").GetProperty("rate").GetDecimal());
        Assert.False(legacy.TryGetProperty("profile", out _));
        Assert.False(legacy.TryGetProperty("connectionString", out _));
        Assert.Equal(50, request.Values["agent"].GetProperty("replay").GetProperty("chunkSize").GetInt32());
        Assert.Equal(new Dictionary<string, string> { ["legacy.source.token"] = "s3cret" }, request.Secrets);
        Assert.Equal(["legacy.connectionString"], request.ClearSecrets);
    }

    [Fact]
    public void Form_SendsUntouchedSettingsBackExactlyAsSaved_AndTracksEdits()
    {
        var saved = Version(4, new
        {
            trackSlug = " padded ",
            cutoverUtc = (string?)null,
            startupRetry = "",
            hosts = new[] { "line\nbreak" },
            source = new { },
            removed = new { }
        });
        var form = AgentConfigurationForm.From(Schema(), saved);
        Assert.False(form.IsDirty);

        var legacy = form.ToRequest(4)!.Values["legacy"];
        Assert.Equal(" padded ", legacy.GetProperty("trackSlug").GetString());
        Assert.Equal(JsonValueKind.Null, legacy.GetProperty("cutoverUtc").ValueKind);
        Assert.Equal("", legacy.GetProperty("startupRetry").GetString());
        Assert.Equal(["line\nbreak"], legacy.GetProperty("hosts").EnumerateArray().Select(e => e.GetString()));
        // A group the saved version had stays, even with every setting in it at its default.
        Assert.Equal(JsonValueKind.Object, legacy.GetProperty("source").ValueKind);
        // A group the agent's schema no longer declares is not sent back.
        Assert.False(legacy.TryGetProperty("removed", out _));

        form.Fields.Single(f => f.Path == "legacy.pageSize").Value = "2000";
        Assert.True(form.IsDirty);
        form.Fields.Single(f => f.Path == "legacy.pageSize").Value = "";
        form.Fields.Single(f => f.Path == "legacy.connectionString").SecretAction = AgentSecretAction.Replace;
        Assert.True(form.IsDirty);

        // Restoring a version that differs only in an explicit null still counts as an edit.
        var fresh = AgentConfigurationForm.From(Schema(), Version(5, new { trackSlug = "arena" }));
        fresh.Load(Version(4, new { trackSlug = "arena", cutoverUtc = (string?)null }), keepSecrets: true);
        Assert.True(fresh.IsDirty);
    }

    [Fact]
    public void Form_ReportsUnreadableValuesAndPlacesServerErrorsOnFields()
    {
        var form = AgentConfigurationForm.From(Schema(), null);
        var fields = form.Fields.ToDictionary(f => f.Path);
        fields["legacy.pageSize"].Value = "lots";
        fields["legacy.source.token"].SecretAction = AgentSecretAction.Replace;
        Assert.Null(form.ToRequest(0));
        Assert.Single(fields["legacy.pageSize"].Errors);
        Assert.Single(fields["legacy.source.token"].Errors);

        fields["legacy.pageSize"].Value = "";
        fields["legacy.source.token"].SecretAction = AgentSecretAction.Keep;
        var request = form.ToRequest(0)!;
        Assert.Empty(request.Values);
        Assert.Null(request.Secrets);
        Assert.Null(request.ClearSecrets);

        form.ShowErrors(["legacy.trackSlug: a value is required.", "legacy.hosts[1]: at most 5 characters.", "comment: at most 500 characters."]);
        Assert.Equal(["a value is required."], fields["legacy.trackSlug"].Errors);
        Assert.Equal(["at most 5 characters."], fields["legacy.hosts"].Errors);
        Assert.Equal(["comment: at most 500 characters."], form.OtherErrors);
    }

    [Fact]
    public void Form_RestoresAnOlderVersionKeepingTheCurrentSecretsAndDiffsVersions()
    {
        var current = Version(2, new { trackSlug = "arena", pageSize = 2000 }, secrets: ["legacy.connectionString"], changed: ["legacy.connectionString"]);
        var older = Version(1, new { trackSlug = "sola-arena", hosts = new[] { "a" } });
        var form = AgentConfigurationForm.From(Schema(), current);
        form.Load(older, keepSecrets: true);
        var fields = form.Fields.ToDictionary(f => f.Path);
        Assert.Equal("sola-arena", fields["legacy.trackSlug"].Value);
        Assert.Equal("", fields["legacy.pageSize"].Value);
        Assert.True(fields["legacy.connectionString"].SecretSet);

        var changes = AgentConfigurationForm.Diff(older, current);
        Assert.Equal(["legacy.connectionString", "legacy.hosts", "legacy.pageSize", "legacy.trackSlug"], changes.Select(c => c.Path));
        Assert.Equal(new AgentSettingChange("legacy.pageSize", null, "2000"), changes[2]);
        Assert.Equal(new AgentSettingChange("legacy.hosts", "[\"a\"]", null), changes[1]);
        Assert.Equal(new AgentSettingChange("legacy.connectionString", null, "••• (set)"), changes[0]);
        Assert.Equal(new AgentSettingChange("legacy.trackSlug", "\"sola-arena\"", "\"arena\""), changes[3]);
        Assert.Equal(2, AgentConfigurationForm.Diff(null, older).Count);
    }

    [Fact]
    public async Task Panel_OffersEditAndHistoryAndSaysWhenTheAgentHasNotPickedUpTheVersion()
    {
        var html = await Render(new AgentConfigurationDTO
        {
            InstallationId = Guid.NewGuid(),
            Schema = Schema(),
            Current = Version(4, new { trackSlug = "arena" }),
            Status = new AgentConfigurationStatusDTO { Version = 3, State = "Applied", ReportedAtUtc = DateTime.UtcNow },
            SecretStorageConfigured = true,
            AgentNotifiedOnSave = true
        });

        Assert.Contains("data-testid=\"agent-configuration-edit\"", html);
        Assert.Contains("data-testid=\"agent-configuration-history\"", html);
        Assert.Contains("Version 4 is saved and waiting for the agent to pick it up.", html);
    }

    [Fact]
    public async Task Editor_RendersSectionsFieldsAndWriteOnlySecrets()
    {
        var form = AgentConfigurationForm.From(Schema(), Version(1, new { trackSlug = "arena" }, secrets: ["legacy.connectionString"]));
        var html = await RenderComponent<AgentConfigurationEditor>(new Dictionary<string, object?>
        {
            [nameof(AgentConfigurationEditor.InstallationId)] = Guid.NewGuid(),
            [nameof(AgentConfigurationEditor.Form)] = form,
            [nameof(AgentConfigurationEditor.ExpectedVersion)] = 1,
            [nameof(AgentConfigurationEditor.LocalOverrides)] = new List<string> { "legacy.pageSize" }
        }, null);

        Assert.Contains("data-testid=\"agent-configuration-section-legacy\"", html);
        Assert.Contains("data-testid=\"agent-configuration-section-agent\"", html);
        Assert.Contains("Advanced: agent library", html);
        Assert.Contains("data-testid=\"agent-setting-legacy.connectionString\"", html);
        Assert.Contains("Replace", html);
        Assert.Contains("Set locally on the agent, so this value is not used", html);
        Assert.Contains("The agent restarts to apply a change", html);
        Assert.Contains("Default: sola-arena", html);
        Assert.DoesNotContain("Host=", html);
    }

    private static readonly JsonElement P3Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "sources": {
              "type": "array", "title": "Decoders", "x-velotime-restart": true, "maxItems": 4,
              "items": {
                "type": "object", "additionalProperties": false,
                "properties": {
                  "id": { "type": "string", "title": "Id", "x-velotime-order": 1 },
                  "host": { "type": "string", "title": "Host", "x-velotime-order": 2 },
                  "port": { "type": "integer", "title": "Port", "minimum": 1, "maximum": 65535, "default": 5403, "x-velotime-order": 3 },
                  "enabled": { "type": "boolean", "title": "Enabled", "x-velotime-order": 4 },
                  "rtcUtcOffsetMinutes": { "type": ["integer", "null"], "title": "RTC offset", "x-velotime-order": 5 }
                },
                "required": ["host"]
              }
            }
          }
        }
        """).RootElement.Clone();

    private static AgentConfigurationSchemaDTO P3() => new()
    {
        AgentType = "P3", AgentVersion = "1.0.0", ReportedAtUtc = DateTime.UtcNow, ReportedByThisAgent = true,
        Sections = new() { ["p3"] = P3Schema }
    };

    private static AgentConfigurationVersionDTO P3Version(int number, object p3) => new()
    {
        Version = number, Values = new() { ["p3"] = JsonSerializer.SerializeToElement(p3) }, CreatedAtUtc = DateTime.UtcNow
    };

    [Fact]
    public void Form_EditsListsOfRecordsRowByRow()
    {
        var saved = P3Version(1, new { sources = new object[] { new { id = "a", host = "10.0.0.1", port = 5403 }, new { id = "b", host = "10.0.0.2", rtcUtcOffsetMinutes = (int?)null } } });
        var form = AgentConfigurationForm.From(P3(), saved);
        var field = Assert.Single(form.Fields);
        Assert.Equal(AgentSettingKind.Records, field.Kind);
        Assert.Equal(["id", "host", "port", "enabled", "rtcUtcOffsetMinutes"], field.Columns.Select(c => c.Key));
        Assert.Equal((AgentSettingKind.Integer, "5403", true), (field.Columns[2].Kind, field.Columns[2].Default, field.Columns[1].Required));
        Assert.Equal("max 4", field.Limits);
        Assert.Equal(["10.0.0.1", "10.0.0.2"], field.Rows.Select(r => r["host"]));
        Assert.Equal("5403", field.Rows[0]["port"]);

        // Untouched records go back exactly as saved, explicit null included.
        Assert.False(form.IsDirty);
        Assert.Equal(saved.Values["p3"].GetRawText(), form.ToRequest(1)!.Values["p3"].GetRawText());

        // Reorder, edit, add and remove; untouched saved values (the explicit null) stay, empty cells are left out.
        field.MoveRow(1, -1);
        field.Rows[1]["port"] = "5404";
        field.AddRow();
        field.Rows[2]["host"] = "10.0.0.3";
        field.Rows[2]["enabled"] = "false";
        Assert.True(form.IsDirty);
        var sources = form.ToRequest(1)!.Values["p3"].GetProperty("sources");
        Assert.Equal("""[{"id":"b","host":"10.0.0.2","rtcUtcOffsetMinutes":null},{"id":"a","host":"10.0.0.1","port":5404},{"host":"10.0.0.3","enabled":false}]""", sources.GetRawText());

        field.RemoveRow(0);
        field.RemoveRow(0);
        field.Rows[0]["host"] = "";
        field.Rows[0]["port"] = "many";
        Assert.Null(form.ToRequest(1));
        Assert.Equal(["Row 1, Host: a value is required.", "Row 1, Port: many: enter a whole number."], field.Errors);

        // A record with nothing set cannot be delivered, so it is refused.
        field.Rows[0]["port"] = "";
        field.Rows[0]["enabled"] = "";
        Assert.Null(form.ToRequest(1));
        Assert.Contains("Row 1: set at least one setting, or remove the entry.", field.Errors);

        // Removing every record leaves the setting out; Timing's errors land on the record they name.
        field.RemoveRow(0);
        Assert.False(form.ToRequest(1)!.Values.ContainsKey("p3"));
        form.ShowErrors(["p3.sources[1].port: at least 1.", "p3.sources: at most 4 items.", "p3.sources[0]: must be a group of settings."]);
        Assert.Equal(["Row 2, Port: at least 1.", "at most 4 items.", "Row 1: must be a group of settings."], field.Errors);
    }

    [Fact]
    public void RecordLists_KeepUntouchedSavedValues_DetectNullSwaps_AndDropRemovedItemSettings()
    {
        var saved = P3Version(1, new { sources = new object[]
        {
            new { id = "", host = "a", rtcUtcOffsetMinutes = (int?)null },
            new { id = "", host = "a", oldSetting = 1 }
        } });
        var form = AgentConfigurationForm.From(P3(), saved);
        var field = form.Fields[0];

        // Untouched: the obsolete item setting is dropped, everything else goes back as saved.
        Assert.False(form.IsDirty);
        Assert.Equal("""[{"id":"","host":"a","rtcUtcOffsetMinutes":null},{"id":"","host":"a"}]""",
            form.ToRequest(1)!.Values["p3"].GetProperty("sources").GetRawText());

        // Rows that differ only by an explicit null still count as moved, and keep their saved values.
        field.MoveRow(0, 1);
        Assert.True(form.IsDirty);
        Assert.Equal("""[{"id":"","host":"a"},{"id":"","host":"a","rtcUtcOffsetMinutes":null}]""",
            form.ToRequest(1)!.Values["p3"].GetProperty("sources").GetRawText());

        // Editing one setting keeps the record's untouched explicit null and empty string.
        field.Rows[1]["port"] = "5404";
        Assert.Equal("""{"id":"","host":"a","port":5404,"rtcUtcOffsetMinutes":null}""",
            form.ToRequest(1)!.Values["p3"].GetProperty("sources")[1].GetRawText());

        // A saved empty list stays an empty list.
        var empty = AgentConfigurationForm.From(P3(), P3Version(2, new { sources = Array.Empty<object>() }));
        Assert.Equal("[]", empty.ToRequest(2)!.Values["p3"].GetProperty("sources").GetRawText());

        // A saved null stays null.
        var none = AgentConfigurationForm.From(P3(), P3Version(3, new { sources = (object?)null }));
        Assert.Equal(JsonValueKind.Null, none.ToRequest(3)!.Values["p3"].GetProperty("sources").ValueKind);
    }

    [Fact]
    public void RecordLists_ShowAndDiffRecordByRecord()
    {
        var before = P3Version(1, new { sources = new object[] { new { host = "10.0.0.1", port = 5403 } } });
        var after = P3Version(2, new { sources = new object[] { new { host = "10.0.0.1", port = 5404 }, new { host = "10.0.0.2" } } });
        Assert.Equal(["p3.sources[0].host", "p3.sources[0].port", "p3.sources[1].host"], AgentConfigurationPanel.Rows(after).Select(r => r.Path));
        Assert.Equal([new AgentSettingChange("p3.sources[0].port", "5403", "5404"), new AgentSettingChange("p3.sources[1].host", null, "\"10.0.0.2\"")],
            AgentConfigurationForm.Diff(before, after));
        var withEmpty = P3Version(3, new { sources = new object[] { new { host = "10.0.0.1", port = 5404 }, new { host = "10.0.0.2" }, new { } } });
        Assert.Equal([new AgentSettingChange("p3.sources[2]", null, "{}")], AgentConfigurationForm.Diff(after, withEmpty));
        Assert.Contains(AgentConfigurationPanel.Rows(withEmpty), row => row.Path == "p3.sources[2]" && row.Value == "{}");
    }

    [Fact]
    public async Task Editor_RendersOneCardPerRecord()
    {
        var form = AgentConfigurationForm.From(P3(), P3Version(1, new { sources = new object[] { new { host = "10.0.0.1" }, new { host = "10.0.0.2" } } }));
        var html = await RenderComponent<AgentConfigurationEditor>(new Dictionary<string, object?>
        {
            [nameof(AgentConfigurationEditor.InstallationId)] = Guid.NewGuid(),
            [nameof(AgentConfigurationEditor.Form)] = form,
            [nameof(AgentConfigurationEditor.ExpectedVersion)] = 1
        }, null);

        Assert.Contains("data-testid=\"agent-setting-p3.sources-row-0\"", html);
        Assert.Contains("data-testid=\"agent-setting-p3.sources-row-1\"", html);
        Assert.Contains("data-testid=\"agent-setting-p3.sources-add\"", html);
        Assert.Contains("Entry 2", html);
        Assert.Contains("Remove entry 1", html);
        Assert.Contains("10.0.0.2", html);
        Assert.Contains("The agent restarts to apply a change", html);

        form.Fields[0].RemoveRow(0);
        form.Fields[0].RemoveRow(0);
        html = await RenderComponent<AgentConfigurationEditor>(new Dictionary<string, object?>
        {
            [nameof(AgentConfigurationEditor.InstallationId)] = Guid.NewGuid(),
            [nameof(AgentConfigurationEditor.Form)] = form
        }, null);
        Assert.Contains("data-testid=\"agent-setting-p3.sources-empty\"", html);
    }

    private static Task<string> Render(AgentConfigurationDTO configuration) =>
        RenderComponent<AgentConfigurationPanel>(new Dictionary<string, object?> { [nameof(AgentConfigurationPanel.InstallationId)] = configuration.InstallationId }, configuration);

    private static async Task<string> RenderComponent<TComponent>(Dictionary<string, object?> parameters, AgentConfigurationDTO? configuration) where TComponent : IComponent
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLocalization(options => options.ResourcesPath = "Resources");
            services.AddMudServices(options => options.PopoverOptions.CheckForPopoverProvider = false);
            services.AddTransient<MudLocalizer, LocalizedMudLocalizer>();
            services.AddSingleton<IJSRuntime, NoJavaScript>();
            services.AddSingleton<NavigationManager, TestNavigation>();
            services.AddSingleton<UnsavedChangesTracker>();
            var service = DispatchProxy.Create<IInfrastructureAdministrationService, ConfigurationService>();
            ((ConfigurationService)(object)service).Configuration = configuration;
            services.AddSingleton(service);
            await using var provider = services.BuildServiceProvider();
            await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var output = await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
                await output.QuiescenceTask;
                return output.ToHtmlString();
            });
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    public class ConfigurationService : DispatchProxy
    {
        public AgentConfigurationDTO? Configuration { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IInfrastructureAdministrationService.GetAgentConfigurationAsync)
                ? Task.FromResult(Configuration!)
                : throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/admin");
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("Static component test.");
    }
}
