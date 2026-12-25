using System.Security.Claims;
using VeloTime.Module.Statistics.Interface.Data;

namespace VeloTime.WebUI.Mud.Client.Services;

/// <summary>The person's real name from their account, as a statistics display name.</summary>
public static class AccountNames
{
    /// <summary>
    /// The account's full name, or its first and last name, normalized and cut to <see cref="ProfileNames.MaxLength"/>;
    /// empty when the account has none. The username is never used: it can be an email address.
    /// </summary>
    public static string ProfileName(ClaimsPrincipal user)
    {
        var name = ProfileNames.Normalize(user.FindFirst("name")?.Value);
        if (name.Length == 0)
            name = ProfileNames.Normalize($"{user.FindFirst("given_name")?.Value} {user.FindFirst("family_name")?.Value}");
        return name.Length > ProfileNames.MaxLength ? name[..ProfileNames.MaxLength].TrimEnd() : name;
    }
}
