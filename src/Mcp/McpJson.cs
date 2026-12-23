using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace VeloTime.Mcp;

/// <summary>
/// Tool results are the APIs' own JSON (camelCase, SI units, UTC), so the generated clients' Newtonsoft models are
/// written back with Newtonsoft; enums as names, as the APIs send them, and nulls left out to keep results small.
/// </summary>
public static class McpJson
{
    private static readonly JsonSerializerSettings Settings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver { NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false } },
        NullValueHandling = NullValueHandling.Ignore,
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        Formatting = Formatting.None,
        Converters = { new StringEnumConverter() },
    };

    public static string Write(object? value) => JsonConvert.SerializeObject(value, Settings);
}
