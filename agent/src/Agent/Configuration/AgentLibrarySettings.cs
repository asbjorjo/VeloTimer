using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging;

namespace VeloTime.Agent.Configuration;

/// <summary>How the agent follows its configuration, bound from <c>Agent:Configuration</c>.</summary>
public sealed class AgentConfigurationOptions
{
    public const string Section = "Agent:Configuration";

    [Display(Name = "Poll interval", Description = "How often the agent checks for a new configuration besides the change notice sent on save.")]
    [Range(typeof(TimeSpan), "00:00:30", "1.00:00:00")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Capability reporting, the <c>reporting</c> group of the <c>agent</c> section (bound from <c>Agent</c>).</summary>
internal sealed class AgentReportingSettings
{
    [Display(Name = "Report capabilities", Description = "Send the agent's capabilities on start-up, on change and on request.")]
    [RestartRequired]
    public bool ReportCapabilities { get; set; } = true;

    [Display(Name = "Report retry delay", Description = "Wait before retrying a capability report that could not be queued.")]
    [RestartRequired, Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan ReportRetryDelay { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>The local outbox, the <c>outbox</c> group of the <c>agent</c> section (bound from <c>MessageBus</c>).</summary>
internal sealed class AgentOutboxSettings
{
    [Display(Name = "Idle poll interval", Description = "Wait between outbox polls when nothing is pending.")]
    [RestartRequired, Range(typeof(TimeSpan), "00:00:00.010", "00:10:00")]
    public TimeSpan OutboxPollIdleSleep { get; set; } = TimeSpan.FromSeconds(5);

    [Display(Name = "Messages per poll", Description = "Outbox messages sent per poll, in order.")]
    [RestartRequired, Range(1, Messaging.MessageBusOptions.MaxOutboxPollBatchSize)]
    public int OutboxPollBatchSize { get; set; } = Messaging.MessageBusOptions.DefaultOutboxPollBatchSize;

    [Display(Name = "Backlog sample interval", Description = "How often the outbox backlog metrics are sampled.")]
    [RestartRequired, Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan OutboxSampleInterval { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>Log levels, the <c>logging</c> group of the <c>agent</c> section (bound from <c>Logging:LogLevel</c>).</summary>
internal sealed class AgentLoggingSettings
{
    [Display(Name = "Default level", Description = "Log level for every category without its own level. Unset keeps the agent's own setting.")]
    public LogLevel? Default { get; set; }

    [Display(Name = "VeloTime level", Description = "Log level for the agent's own (VeloTime) categories.")]
    public LogLevel? VeloTime { get; set; }
}
