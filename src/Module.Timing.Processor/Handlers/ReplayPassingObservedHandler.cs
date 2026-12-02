using SlimMessageBus;
using VeloTime.Agent.Interface.Messages.Events;
using VeloTime.Module.Timing.Messaging;

namespace VeloTime.Module.Timing.Handlers;

/// <summary>
/// The replay lane's <see cref="PassingObservedV1"/> consumer (<c>Timing:Processor:Mode=Replay</c>, subscription
/// <c>timing-replay</c>, no sessions): waits for <see cref="TimingReplayBackPressure"/>, then records the passing exactly
/// as the live lane does. Passings may arrive in any order; Timing deduplicates on installation and source passing ID.
/// </summary>
public sealed class ReplayPassingObservedHandler(PassingObservedHandler inner, TimingReplayBackPressure backPressure)
    : IConsumer<PassingObservedV1>, IConsumerWithContext
{
    public required IConsumerContext Context { get; set; }

    public async Task OnHandle(PassingObservedV1 message, CancellationToken cancellationToken)
    {
        await backPressure.WaitAsync(cancellationToken);
        inner.Context = Context;
        await inner.OnHandle(message, cancellationToken);
    }
}
