using Microsoft.EntityFrameworkCore;
using VeloTime.Agent.Storage;

namespace VeloTime.Agent.Enrollment;

/// <summary>Reads and replaces the agent's single <see cref="AgentIdentity"/>.</summary>
public interface IAgentIdentityStore
{
    Task<AgentIdentity?> GetAsync(CancellationToken cancellationToken);
    Task SaveAsync(AgentIdentity identity, CancellationToken cancellationToken);
}

internal sealed class AgentIdentityStore(Func<AgentDbContext> contexts) : IAgentIdentityStore
{
    public async Task<AgentIdentity?> GetAsync(CancellationToken cancellationToken)
    {
        await using var db = contexts();
        return await db.Identities.AsNoTracking().SingleOrDefaultAsync(x => x.Id == AgentIdentity.SingletonId, cancellationToken);
    }

    public async Task SaveAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        await using var db = contexts();
        identity.Id = AgentIdentity.SingletonId;
        var existing = await db.Identities.SingleOrDefaultAsync(x => x.Id == AgentIdentity.SingletonId, cancellationToken);
        if (existing is null) db.Identities.Add(identity);
        else db.Entry(existing).CurrentValues.SetValues(identity);
        await db.SaveChangesAsync(cancellationToken);
    }
}
