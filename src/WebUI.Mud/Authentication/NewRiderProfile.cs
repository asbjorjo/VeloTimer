using System.Security.Claims;
using VeloTime.Module.Statistics.Client;
using VeloTime.Module.Statistics.Interface.Data;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.WebUI.Mud;

/// <summary>
/// Gives a person signing in without a statistics profile one named after their account, so the Statistics processor,
/// which knows only user ids, does not later create it as "Rider {id}".
/// </summary>
public sealed class NewRiderProfile(IStatisticsClient statistics, ILogger<NewRiderProfile> logger)
{
    /// <summary>The longest a sign-in waits for Statistics.</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Creates the missing profile, public like the processor's. An existing profile is left as it is, also one that
    /// still has the placeholder name. A failure is logged and never stops the sign-in; the next sign-in tries again.
    /// </summary>
    /// <param name="http">The sign-in callback's request.</param>
    /// <param name="user">The person signing in, whose tokens are already stored.</param>
    public async Task EnsureAsync(HttpContext http, ClaimsPrincipal user)
    {
        var name = AccountNames.ProfileName(user);
        if (!ProfileNames.IsValid(name)) return;

        // The callback runs before the request has a user, and the Statistics client sends the request user's token.
        var previous = http.User;
        http.User = user;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            timeout.CancelAfter(Timeout);
            var profile = await statistics.GetOwnOwnerProfileAsync(timeout.Token);
            if (profile.ProfileName is not null) return;
            await statistics.SaveOwnProfileNameAsync(new Module.Statistics.Client.ProfileNameDTO { Name = name }, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The statistics profile of a new rider could not be created at sign-in.");
        }
        finally
        {
            http.User = previous;
        }
    }
}
