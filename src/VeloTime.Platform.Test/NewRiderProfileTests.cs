using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using VeloTime.Module.Statistics.Client;
using VeloTime.WebUI.Mud;
using VeloTime.WebUI.Mud.Client.Services;

namespace VeloTime.Platform.Test;

/// <summary>The account name a new rider's statistics profile gets; the sign-in itself is covered by the OidcCallback tests.</summary>
public sealed class NewRiderProfileTests
{
    [Theory]
    [InlineData("Ada Lovelace", "Augusta", "King", "Ada Lovelace")]
    [InlineData(null, " Ada ", "Lovelace", "Ada Lovelace")]
    [InlineData(" ", "Ada", null, "Ada")]
    [InlineData(null, null, null, "")]
    [InlineData("123456789012345678901234567890123456789 12", null, null, "123456789012345678901234567890123456789")]
    public void ProfileName_UsesTheRealNameAndNeverTheUsername(string? name, string? given, string? family, string expected) =>
        Assert.Equal(expected, AccountNames.ProfileName(User(("name", name), ("given_name", given), ("family_name", family))));

    [Fact]
    public async Task Ensure_LeavesStatisticsAloneWithoutARealName()
    {
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, _) => null);

        await new NewRiderProfile(statistics, NullLogger<NewRiderProfile>.Instance).EnsureAsync(new DefaultHttpContext(), User());

        // Not thrown from the client: the service swallows every failure.
        Assert.Empty(((PlatformServiceTests.TestProxy)(object)statistics).Calls);
    }

    [Fact]
    public async Task Ensure_RestoresTheRequestUser()
    {
        var http = new DefaultHttpContext();
        var before = http.User;
        var rider = User(("name", "Ada Lovelace"));
        ClaimsPrincipal? during = null;
        var statistics = PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, _) =>
        {
            during = http.User;
            return new OwnerProfileDTO { ProfileName = "Ada" };
        });

        await new NewRiderProfile(statistics, NullLogger<NewRiderProfile>.Instance).EnsureAsync(http, rider);

        Assert.Same(rider, during);
        Assert.Same(before, http.User);
    }

    /// <summary>For sign-in tests without an account name, which never reach Statistics.</summary>
    internal static NewRiderProfile Unused() =>
        new(PlatformServiceTests.TestProxy.Create<IStatisticsClient>((_, _) => null), NullLogger<NewRiderProfile>.Instance);

    private static ClaimsPrincipal User(params (string Type, string? Value)[] claims) =>
        new(new ClaimsIdentity(claims.Where(claim => claim.Value is not null).Select(claim => new Claim(claim.Type, claim.Value!))
            .Append(new Claim("preferred_username", "ada@example.org")), "test"));
}
