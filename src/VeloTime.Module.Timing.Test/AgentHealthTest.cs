using VeloTime.Module.Timing;
using VeloTime.Module.Timing.Interface.Data;
using VeloTime.Module.Timing.Model;
using VeloTime.Module.Timing.Service;

namespace VeloTime.Module.Timing.Test;

public class AgentHealthTest
{
    private static readonly DateTime Now = new(2026, 12, 9, 20, 0, 0, DateTimeKind.Utc);
    private static readonly TimingOptions Options = new();

    [Theory]
    [InlineData(AgentStatus.Active, -60, null, AgentHealth.Online)]
    [InlineData(AgentStatus.Active, -300, null, AgentHealth.Online)]
    [InlineData(AgentStatus.Active, -301, -600, AgentHealth.Idle)]
    [InlineData(AgentStatus.Active, null, -3600, AgentHealth.Idle)]
    [InlineData(AgentStatus.Active, -301, -3601, AgentHealth.Offline)]
    [InlineData(AgentStatus.Active, null, null, AgentHealth.Offline)]
    [InlineData(AgentStatus.Pending, -10, -10, AgentHealth.Pending)]
    [InlineData(AgentStatus.Revoked, -10, -10, AgentHealth.Revoked)]
    public void Health_FollowsLastContactAndTokenFetch(AgentStatus status, int? seenSeconds, int? tokenSeconds, string expected)
    {
        var seen = seenSeconds is { } s ? Now.AddSeconds(s) : (DateTime?)null;
        var token = tokenSeconds is { } t ? Now.AddSeconds(t) : (DateTime?)null;
        Assert.Equal(expected, LoopHealthService.Health(status, seen, token, Now, Options));
    }
}
