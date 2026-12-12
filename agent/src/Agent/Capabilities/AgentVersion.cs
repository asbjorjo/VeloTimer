using System.Reflection;

namespace VeloTime.Agent.Capabilities;

internal static class AgentVersion
{
    /// <summary>
    /// The entry assembly's informational version without SourceLink build metadata ("+&lt;commit&gt;"), so a concrete
    /// agent reports its own version.
    /// </summary>
    public static string Default()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AgentVersion).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "unknown";
        var plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }
}
