using Microsoft.Extensions.Configuration;

namespace VeloTime.Module.Common.Operations;

/// <summary>
/// Service Bus session consumer limits for the processors, from <c>Messaging:Consumer</c>.
/// </summary>
/// <remarks>
/// Passings are sessioned per transponder. A session processor holds a session until no message arrives for
/// <see cref="SessionIdleTimeout"/>, and holds at most <see cref="MaxConcurrentSessions"/> at once. A rider on track
/// passes a loop every few seconds, so with too few slots or a long idle timeout the first riders keep their sessions
/// and everyone else's passings wait (they are not lost, only late).
/// </remarks>
public sealed record SessionConsumerSettings(int MaxConcurrentSessions, TimeSpan SessionIdleTimeout)
{
    public const string Section = "Messaging:Consumer";
    public const int DefaultMaxConcurrentSessions = 32;
    public static readonly TimeSpan DefaultSessionIdleTimeout = TimeSpan.FromSeconds(1);

    public static SessionConsumerSettings From(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        var sessions = section.GetValue(nameof(MaxConcurrentSessions), DefaultMaxConcurrentSessions);
        var idle = section.GetValue(nameof(SessionIdleTimeout), DefaultSessionIdleTimeout);
        if (sessions is < 1 or > 1000)
            throw new InvalidOperationException($"{Section}:{nameof(MaxConcurrentSessions)} must be between 1 and 1000.");
        if (idle <= TimeSpan.Zero)
            throw new InvalidOperationException($"{Section}:{nameof(SessionIdleTimeout)} must be positive.");
        return new(sessions, idle);
    }
}
