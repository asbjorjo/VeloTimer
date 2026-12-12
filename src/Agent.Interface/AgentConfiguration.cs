using System.Text.Json;

namespace VeloTime.Agent.Interface;

/// <summary>
/// Remote agent configuration (docs/agent-remote-configuration-plan.md). An agent describes its settings as one JSON
/// Schema per section, reports them with <see cref="AgentConfigurationSchemaReportV1"/>, fetches its values as
/// <see cref="AgentConfigurationV1"/> and reports what it did with each version as <see cref="AgentConfigurationStatusV1"/>.
/// </summary>
public static class AgentConfiguration
{
    /// <summary>The library's own section (replay, outbox, logging). Every other section belongs to the agent type.</summary>
    public const string AgentSection = "agent";

    /// <summary>Section names: lowercase letter first, then lowercase letters, digits and dashes, 2 to 32 characters.</summary>
    public const string SectionNamePattern = "^[a-z][a-z0-9-]{1,31}$";

    /// <summary>Setting names inside a section: a letter first, then letters and digits (camelCase), up to 64 characters.</summary>
    public const string KeyPattern = "^[A-Za-z][A-Za-z0-9]{0,63}$";

    /// <summary>Largest schema report Timing accepts, in bytes of JSON.</summary>
    public const int MaxSchemaReportBytes = 64 * 1024;

    /// <summary>
    /// The lowest <see cref="AgentControl.ProtocolVersion"/> that handles <see cref="Messages.Control.ConfigurationChangedV1"/>.
    /// Timing sends the hint only to agents that reported it; others pick changes up when they poll.
    /// </summary>
    public const int MinimumProtocolVersion = 2;

    /// <summary>
    /// Schema keywords VeloTime adds to the supported JSON Schema subset. Anything else outside the subset makes Timing
    /// refuse the report.
    /// </summary>
    public static class Keywords
    {
        /// <summary><c>true</c>: the value is write-only in Admin, stored encrypted and only ever sent to the agent.</summary>
        public const string Secret = "x-velotime-secret";
        /// <summary><c>true</c>: the agent applies a change by restarting.</summary>
        public const string Restart = "x-velotime-restart";
        /// <summary>An integer: the field's place in the admin form, lowest first.</summary>
        public const string Order = "x-velotime-order";
    }

    /// <summary>Values of the JSON Schema <c>format</c> keyword in the supported subset.</summary>
    public static class Formats
    {
        /// <summary>An ISO 8601 UTC timestamp, for <see cref="DateTime"/> settings.</summary>
        public const string DateTime = "date-time";
        /// <summary>
        /// A .NET time span in constant format, <c>[d.]hh:mm:ss[.fffffff]</c>, as configuration binding reads it, for
        /// <see cref="TimeSpan"/> settings.
        /// </summary>
        public const string TimeSpan = "time-span";
        /// <summary>An absolute URI.</summary>
        public const string Uri = "uri";
        /// <summary>A host name or IP address.</summary>
        public const string Hostname = "hostname";
    }

    /// <summary>Values of <see cref="AgentConfigurationStatusV1.State"/>.</summary>
    public static class States
    {
        /// <summary>The agent runs with the version.</summary>
        public const string Applied = "Applied";
        /// <summary>The agent refused the version (see the errors) and keeps running with the one before.</summary>
        public const string Rejected = "Rejected";
        /// <summary>The agent accepted the version and restarts to apply it.</summary>
        public const string RestartPending = "RestartPending";
        /// <summary>The agent has no configuration yet and holds its own work until it gets one.</summary>
        public const string WaitingForConfiguration = "WaitingForConfiguration";

        public static readonly IReadOnlyList<string> All = [Applied, Rejected, RestartPending, WaitingForConfiguration];
    }
}

/// <summary>
/// The agent's settings, one JSON Schema object per section, keyed by section name. Sent with
/// <c>PUT /api/timing/agents/configuration/schema</c> after enrollment and on every start.
/// </summary>
public class AgentConfigurationSchemaReportV1
{
    /// <summary>The constant the agent passes to <c>ConfigureAgent</c>, e.g. <c>X2</c>.</summary>
    public required string AgentType { get; init; }
    public required string AgentVersion { get; init; }
    /// <summary>Section name to schema; each schema is an object schema in the supported subset.</summary>
    public required Dictionary<string, JsonElement> Sections { get; init; }
}

/// <summary>
/// The configuration for one agent, from <c>GET /api/timing/agents/configuration</c>. <see cref="Version"/> is 0 while
/// an administrator has saved none. Secret values are included in clear: the response goes only to the agent itself.
/// </summary>
public class AgentConfigurationV1
{
    public int Version { get; init; }
    /// <summary>Section name to an object of setting values.</summary>
    public required Dictionary<string, JsonElement> Sections { get; init; }
}

/// <summary>
/// What the agent did with a configuration version, sent with <c>POST /api/timing/agents/configuration/status</c>.
/// <see cref="State"/> is one of <see cref="AgentConfiguration.States"/>.
/// </summary>
public class AgentConfigurationStatusV1
{
    public int Version { get; init; }
    public required string State { get; init; }
    /// <summary>Why the version was rejected, one message per problem.</summary>
    public List<string>? Errors { get; init; }
    /// <summary>
    /// Settings a local source (environment, command line) overrides, as <c>section.key</c>; the platform's value for
    /// them is not used.
    /// </summary>
    public List<string>? LocalOverrides { get; init; }
}
