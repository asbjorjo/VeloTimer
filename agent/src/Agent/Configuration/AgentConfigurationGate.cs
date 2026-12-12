namespace VeloTime.Agent.Configuration;

/// <summary>
/// Opens once the agent runs a valid configuration from the platform (or at once in static mode). Workers that must not
/// start on defaults await <see cref="WaitForConfigurationAsync"/>; the library itself (tokens, capability reports,
/// control commands) runs regardless, so a new agent shows up in Admin waiting to be configured.
/// </summary>
public interface IAgentConfigurationGate
{
    bool IsOpen { get; }
    Task WaitForConfigurationAsync(CancellationToken cancellationToken);
}

internal sealed class AgentConfigurationGate : IAgentConfigurationGate
{
    private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AgentConfigurationGate(bool open = false)
    {
        if (open) Open();
    }

    public bool IsOpen => opened.Task.IsCompleted;

    public void Open() => opened.TrySetResult();

    public Task WaitForConfigurationAsync(CancellationToken cancellationToken) => opened.Task.WaitAsync(cancellationToken);
}
