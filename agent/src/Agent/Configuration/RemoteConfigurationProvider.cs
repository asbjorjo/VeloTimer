using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using VeloTime.Agent.Interface;

namespace VeloTime.Agent.Configuration;

/// <summary>
/// The configuration layer for settings from the platform (docs/agent-remote-configuration-plan.md, section 5). It sits
/// above <c>appsettings.json</c> and code defaults and below environment variables and the command line, and maps
/// <c>sections.legacy.trackSlug</c> to <c>Legacy:trackSlug</c> and so on, so options classes and
/// <c>IOptionsMonitor</c> consumers keep working. Applying a new version raises the reload token.
/// </summary>
public sealed class RemoteConfigurationProvider : ConfigurationProvider, IConfigurationSource
{
    private readonly AgentSettingsRegistry registry;
    private AgentConfigurationV1? current;

    internal RemoteConfigurationProvider(AgentSettingsRegistry registry, AgentConfigurationV1? configuration)
    {
        this.registry = registry;
        current = configuration;
        registry.Changed += () =>
        {
            Load();
            OnReload();
        };
        Load();
    }

    /// <summary>The applied version; 0 before the first saved configuration.</summary>
    public int Version => current?.Version ?? 0;

    internal AgentConfigurationV1? Current => current;

    internal IReadOnlyDictionary<string, AgentSettingsRegistry.Setting> Settings { get; private set; } =
        new Dictionary<string, AgentSettingsRegistry.Setting>();

    public override void Load()
    {
        Settings = registry.Flatten(current);
        Data = Settings.ToDictionary(pair => pair.Key, pair => pair.Value.Value, StringComparer.OrdinalIgnoreCase);
    }

    internal void Apply(AgentConfigurationV1 configuration)
    {
        current = configuration;
        Load();
        OnReload();
    }

    IConfigurationProvider IConfigurationSource.Build(IConfigurationBuilder builder) => this;

    /// <summary>
    /// Where the remote layer goes: after the last file source (appsettings) and before the next environment or command
    /// line source, else last. Code defaults added before it (as the legacy agent's are) stay below.
    /// </summary>
    internal static void Insert(IConfigurationBuilder builder, RemoteConfigurationProvider provider)
    {
        var sources = builder.Sources;
        var start = 0;
        for (var i = 0; i < sources.Count; i++)
            if (sources[i] is FileConfigurationSource) start = i + 1;
        var index = sources.Count;
        for (var i = start; i < sources.Count; i++)
            if (sources[i] is EnvironmentVariablesConfigurationSource or CommandLineConfigurationSource)
            {
                index = i;
                break;
            }
        sources.Insert(index, provider);
    }

    /// <summary>
    /// The remote settings a source above this layer sets too (an environment variable or the command line), as
    /// <c>section.key</c> paths.
    /// </summary>
    internal List<string> LocalOverrides(IConfigurationRoot configuration) => LocalOverrides(configuration, Settings);

    /// <summary>The settings of <paramref name="settings"/> (a version's) that a source above this layer overrides.</summary>
    internal List<string> LocalOverrides(IConfigurationRoot configuration, IReadOnlyDictionary<string, AgentSettingsRegistry.Setting> settings)
    {
        var above = Above(configuration);
        return settings.Where(setting => above.Any(p => p.TryGet(setting.Key, out _)))
            .Select(setting => setting.Value.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Whether a source above this layer sets <paramref name="key"/>, whether or not the remote version has it yet.</summary>
    internal bool IsOverridden(IConfigurationRoot configuration, string key) => Above(configuration).Any(p => p.TryGet(key, out _));

    private List<IConfigurationProvider> Above(IConfigurationRoot configuration) =>
        configuration.Providers.SkipWhile(p => !ReferenceEquals(p, this)).Skip(1).ToList();

    /// <summary>A version passed over at start-up because the library's own settings failed with it, for the worker to report.</summary>
    internal (int Version, List<string> Errors, AgentConfigurationV1 Candidate)? StartupRejection { get; set; }

    /// <summary>The versions start-up could run, best first (fetched, then cached); re-checked as agent settings are added.</summary>
    internal IReadOnlyList<AgentConfigurationV1> Candidates { get; set; } = [];

    /// <summary>
    /// <paramref name="configuration"/> as it would read with <paramref name="next"/> in place of the current remote
    /// values: every other layer copied as it stands.
    /// </summary>
    internal IConfigurationRoot Preview(IConfigurationRoot configuration, IReadOnlyDictionary<string, AgentSettingsRegistry.Setting> next)
    {
        var builder = new ConfigurationBuilder();
        foreach (var provider in configuration.Providers)
            builder.AddInMemoryCollection(ReferenceEquals(provider, this)
                ? next.ToDictionary(pair => pair.Key, pair => pair.Value.Value)
                : Dump(provider));
        return builder.Build();
    }

    private static Dictionary<string, string?> Dump(IConfigurationProvider provider)
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Walk(string? parent)
        {
            foreach (var key in provider.GetChildKeys([], parent).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var path = parent is null ? key : $"{parent}:{key}";
                if (provider.TryGet(path, out var value)) data[path] = value;
                Walk(path);
            }
        }
        Walk(null);
        return data;
    }
}
