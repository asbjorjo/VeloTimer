using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using VeloTime.Agent.Interface;

namespace VeloTime.Agent.Enrollment;

/// <summary>
/// Start-up enrollment (docs/agent-onboarding-plan.md, section 5). Reuses the stored identity on restart, and trades
/// <c>Agent:EnrollmentCode</c> for a new one when nothing is stored or the configured code is not the one that produced
/// the stored identity. A refused code fails start-up with a message for the operator.
/// </summary>
public sealed class AgentEnrollment(IAgentIdentityStore store, AgentEnrollmentClient client, TimeProvider time, ILogger logger)
{
    /// <param name="apiUrl">The address this client talks to (see <see cref="ResolveApiUrl"/>); stored with the identity.</param>
    public async Task<AgentIdentity> EnsureEnrolledAsync(string? enrollmentCode, CancellationToken cancellationToken, Uri? apiUrl = null)
    {
        var stored = await store.GetAsync(cancellationToken);
        var codeHash = string.IsNullOrWhiteSpace(enrollmentCode) ? null : HashCode(enrollmentCode);

        AgentIdentity identity;
        if (stored is not null && (codeHash is null || codeHash == stored.EnrollmentCodeHash))
        {
            identity = stored;
            logger.LogInformation("Agent {AgentId} is enrolled (since {EnrolledAtUtc:u}).", identity.AgentId, identity.EnrolledAtUtc);
        }
        else if (codeHash is null)
        {
            throw new InvalidOperationException(
                "This agent is not enrolled yet. Set Agent:EnrollmentCode (VELOTIME_Agent__EnrollmentCode) to the code from " +
                "Admin → Timing installations → Agent access, and start the agent again.");
        }
        else
        {
            identity = await EnrollAsync(enrollmentCode!, codeHash, stored, cancellationToken);
        }

        if (apiUrl is not null && identity.ApiUrl != apiUrl.AbsoluteUri)
        {
            identity.ApiUrl = apiUrl.AbsoluteUri;
            await store.SaveAsync(identity, cancellationToken);
        }

        if (identity.FullyQualifiedNamespace is null)
        {
            // Enrolled before the token service had its signing keys: the token response names the namespace.
            try
            {
                var tokens = await client.GetTokensAsync(identity.AgentSecret, cancellationToken);
                identity.FullyQualifiedNamespace = tokens.FullyQualifiedNamespace;
                await store.SaveAsync(identity, cancellationToken);
            }
            catch (AgentTokenServiceException ex)
            {
                throw new InvalidOperationException(
                    $"Agent {identity.AgentId} is enrolled, but the Timing token service cannot name the Service Bus namespace yet ({ex.Message}). " +
                    "Start the agent again once the token service is configured.", ex);
            }
        }
        return identity;
    }

    private async Task<AgentIdentity> EnrollAsync(string code, string codeHash, AgentIdentity? stored, CancellationToken cancellationToken)
    {
        if (stored is not null)
            logger.LogWarning("Agent:EnrollmentCode is not the code agent {AgentId} enrolled with; enrolling again with the new code.", stored.AgentId);

        Module.Timing.Interface.Data.AgentEnrollmentDTO enrollment;
        try
        {
            // Only the secret goes to Timing; the address in a VT1 code is where this client already points.
            enrollment = await client.EnrollAsync(AgentEnrollmentCode.Parse(code).Secret, cancellationToken);
        }
        catch (AgentCredentialRefusedException ex)
        {
            throw new InvalidOperationException(
                $"Enrollment failed: {ex.Message} Enrollment codes work once and for 48 hours. Ask the administrator for a new " +
                "code (Admin → Timing installations → Agent access), set it as Agent:EnrollmentCode and start the agent again.", ex);
        }

        if (stored is not null && stored.AgentId != enrollment.AgentId)
            logger.LogWarning("The new enrollment code belongs to agent {AgentId}, not {PreviousAgentId}; messages still in the outbox keep the old ID.",
                enrollment.AgentId, stored.AgentId);

        var identity = new AgentIdentity
        {
            AgentId = enrollment.AgentId,
            AgentSecret = enrollment.AgentSecret,
            EnrollmentCodeHash = codeHash,
            FullyQualifiedNamespace = enrollment.FullyQualifiedNamespace,
            AgentTopic = enrollment.AgentTopic,
            ControlTopic = enrollment.ControlTopic,
            ControlSubscription = enrollment.ControlSubscription,
            EnrolledAtUtc = time.GetUtcNow().UtcDateTime
        };
        await store.SaveAsync(identity, cancellationToken);
        logger.LogInformation("Agent {AgentId} enrolled.", identity.AgentId);
        return identity;
    }

    /// <summary>
    /// Where the agent talks to the platform: <c>Agent:ApiUrl</c> when set (a development override), else the stored
    /// address while the stored identity is reused, else the address in the enrollment code, which must be <c>https</c>
    /// (<c>http</c> only for localhost and cluster service names).
    /// </summary>
    public static Uri ResolveApiUrl(AgentIdentity? stored, string? enrollmentCode, string? configuredApiUrl)
    {
        if (!string.IsNullOrWhiteSpace(configuredApiUrl))
            return new Uri(configuredApiUrl.EndsWith('/') ? configuredApiUrl : configuredApiUrl + "/");
        var code = string.IsNullOrWhiteSpace(enrollmentCode) ? null : enrollmentCode;
        var reusesStored = stored is not null && (code is null || HashCode(code) == stored.EnrollmentCodeHash);
        if (reusesStored && stored!.ApiUrl is { } storedUrl) return new Uri(storedUrl);
        if (code is not null)
        {
            Uri? root;
            try
            {
                root = AgentEnrollmentCode.Parse(code).ApiRoot;
            }
            catch (FormatException exception)
            {
                throw new InvalidOperationException(exception.Message, exception);
            }
            if (root is null)
                throw new InvalidOperationException(
                    "This enrollment code carries no API address. Ask the administrator for a new code (Admin → Timing installations → " +
                    "Agent access) or set Agent:ApiUrl (VELOTIME_Agent__ApiUrl).");
            if (!AgentEnrollmentCode.IsSafeAddress(root))
                throw new InvalidOperationException(
                    $"The enrollment code points at {root}, which is not https. The agent sends its secret there, so it only accepts " +
                    "https (http only for localhost or a cluster service name). Check the code, or ask the administrator for a new one.");
            return root;
        }
        if (stored is not null)
            throw new InvalidOperationException(
                $"Agent {stored.AgentId} enrolled before agents stored their API address. Set Agent:ApiUrl (VELOTIME_Agent__ApiUrl) " +
                "for one start, or enroll again with a new code.");
        throw new InvalidOperationException(
            "This agent is not enrolled yet. Set Agent:EnrollmentCode (VELOTIME_Agent__EnrollmentCode) to the code from " +
            "Admin → Timing installations → Agent access, and start the agent again.");
    }

    /// <summary>The Timing API ignores case, spaces and dashes in codes, so the same code always hashes the same.</summary>
    internal static string HashCode(string code)
    {
        var normalized = new string(code.Where(c => c != '-' && !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant).ToArray());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}
