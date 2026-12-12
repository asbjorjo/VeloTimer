namespace VeloTime.Agent.Service;

/// <summary>
/// Implemented by agents that can pause and resume their live traffic; registering one advertises
/// <c>control.pause-resume</c>. The shared library calls it for <c>PauseAgentCommand</c> and <c>ResumeAgentCommand</c>
/// and then records the result in <see cref="AgentPauseState"/>. Passing replays follow that state: while paused, new
/// replay requests are rejected as <c>Paused</c> and a running replay holds until resumed, so an implementation only
/// needs to stop its own live publishing. Throw to refuse a command; the tracked state is then left unchanged.
/// </summary>
public interface IControlService
{
    Task ResumeAgent();
    Task PauseAgent();
}
