using System.Text.Json;
using VeloTime.Agent.Interface;
using Assert = Xunit.Assert;

namespace VeloTime.Workers.Test;

/// <summary>Lists of records in the agent settings dialect (issue #440): schema check and value check.</summary>
public sealed class AgentConfigurationRecordListTests
{
    private static readonly JsonElement Schema = Json(new Dictionary<string, object>
    {
        ["type"] = "object",
        ["properties"] = new Dictionary<string, object>
        {
            ["sources"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                [AgentConfiguration.Keywords.Restart] = true,
                ["maxItems"] = 4,
                ["items"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["host"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "hostname" },
                        ["port"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 65535, ["default"] = 5403 },
                        ["rtcUtcOffsetMinutes"] = new Dictionary<string, object> { ["type"] = new[] { "integer", "null" } }
                    },
                    ["required"] = new[] { "host" }
                }
            }
        }
    });

    [Fact]
    public void ObjectItems_PassTheSchemaCheck()
    {
        Assert.Empty(AgentConfigurationSchemaValidator.CheckSchema("p3", Schema));
    }

    [Fact]
    public void ObjectItems_HoldOnlyScalarsWithoutSecretOrRestart()
    {
        var schema = Json(new
        {
            type = "object",
            properties = new
            {
                sources = new
                {
                    type = "array",
                    items = new Dictionary<string, object>
                    {
                        ["type"] = "object",
                        ["properties"] = new Dictionary<string, object>
                        {
                            ["tags"] = new { type = "array", items = new { type = "string" } },
                            ["inner"] = new { type = "object", properties = new { } },
                            ["password"] = new Dictionary<string, object> { ["type"] = "string", [AgentConfiguration.Keywords.Secret] = true },
                            ["mode"] = new Dictionary<string, object> { ["type"] = "string", ["oneOf"] = Array.Empty<object>() }
                        },
                        ["additionalProperties"] = true
                    }
                },
                nullableItems = new { type = "array", items = new { type = new[] { "object", "null" }, properties = new { } } }
            }
        });
        var errors = AgentConfigurationSchemaValidator.CheckSchema("p3", schema);
        foreach (var expected in new[]
                 {
                     "p3.sources[].tags: list items can only hold strings, numbers or booleans.",
                     "p3.sources[].inner: list items can only hold strings, numbers or booleans.",
                     "p3.sources[].password: item settings cannot be secret (lists hold no secrets) or restart (mark the whole list instead).",
                     "p3.sources[].mode: keyword oneOf is not supported.",
                     "p3.sources[]: additionalProperties may only be false."
                 })
            Assert.Contains(expected, errors);
        Assert.Contains(errors, e => e.StartsWith("p3.nullableItems[]: type must be one of", StringComparison.Ordinal));
    }

    [Fact]
    public void RecordValues_AreCheckedPerItemWithTheirIndex()
    {
        var valid = Json(new { sources = new object[] { new { host = "10.0.0.1" }, new { host = "decoder-2", port = 5404, rtcUtcOffsetMinutes = (int?)null } } });
        Assert.Empty(AgentConfigurationSchemaValidator.CheckValues("p3", Schema, valid, new HashSet<string>()));

        var invalid = Json(new { sources = new object?[] { new { port = 0 }, new { host = "decoder", extra = 1 }, "decoder", null, new { } } });
        var errors = AgentConfigurationSchemaValidator.CheckValues("p3", Schema, invalid, new HashSet<string>());
        foreach (var expected in new[]
                 {
                     "p3.sources: at most 4 items.",
                     "p3.sources[0].port: at least 1.",
                     "p3.sources[0].host: a value is required.",
                     "p3.sources[1].extra: unknown setting.",
                     "p3.sources[2]: must be a group of settings.",
                     "p3.sources[3]: must be a group of settings.",
                     "p3.sources[4]: set at least one setting."
                 })
            Assert.Contains(expected, errors);
        Assert.Equal(7, errors.Count);
    }

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
}
