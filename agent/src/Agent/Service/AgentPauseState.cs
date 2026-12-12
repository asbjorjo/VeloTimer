namespace VeloTime.Agent.Service;

/// <summary>
/// Whether the agent is paused, as far as the shared library knows: set when <c>PauseAgentHandler</c> has called
/// <see cref="IControlService.PauseAgent"/> and cleared when <c>ResumeAgentHandler</c> has called
/// <see cref="IControlService.ResumeAgent"/>. Passing replays use it: a request while paused is rejected as
/// <c>Paused</c>, and a running replay holds before its next chunk until the agent is resumed.
/// </summary>
/// <remarks>
/// Kept in memory only, so a restarted agent starts unpaused. That matches agents whose own pause does not survive a
/// restart; an agent that starts paused should call <see cref="Pause"/> itself.
/// </remarks>
public sealed class AgentPauseState
{
    private readonly object gate = new();
    private TaskCompletionSource resumed = NewResumed(completed: true);

    /// <summary>Whether the agent is paused.</summary>
    public bool IsPaused
    {
        get { lock (gate) return !resumed.Task.IsCompleted; }
    }

    /// <summary>Marks the agent paused. Does nothing when it already is.</summary>
    public void Pause()
    {
        lock (gate)
        {
            if (resumed.Task.IsCompleted) resumed = NewResumed(completed: false);
        }
    }

    /// <summary>Marks the agent running again and releases everything waiting in <see cref="WaitUntilResumedAsync"/>.</summary>
    public void Resume()
    {
        lock (gate) resumed.TrySetResult();
    }

    /// <summary>Completes at once when the agent is not paused, otherwise when it is resumed.</summary>
    public Task WaitUntilResumedAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (gate) task = resumed.Task;
        return task.IsCompleted ? Task.CompletedTask : task.WaitAsync(cancellationToken);
    }

    private static TaskCompletionSource NewResumed(bool completed)
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed) source.SetResult();
        return source;
    }
}
