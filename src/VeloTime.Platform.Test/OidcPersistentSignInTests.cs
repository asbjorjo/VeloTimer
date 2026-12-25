using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using VeloTime.WebUI.Mud;
using VeloTime.WebUI.Mud.Client.Privacy;

namespace VeloTime.Platform.Test;

public sealed class OidcPersistentSignInTests
{
    [Fact]
    public async Task TicketReceived_MarksTheSignInPersistent()
    {
        var properties = new AuthenticationProperties();
        var context = new TicketReceivedContext(
            new DefaultHttpContext(),
            new AuthenticationScheme("oidc", "oidc", typeof(OpenIdConnectHandler)),
            new OpenIdConnectOptions(),
            new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "rider")], "oidc")), properties, "oidc"));

        await new OidcEvents(PlatformServiceTests.TestProxy.Create<Duende.AccessTokenManagement.OpenIdConnect.IUserTokenStore>(
            (_, _) => null), NewRiderProfileTests.Unused()).TicketReceived(context);

        Assert.True(context.Properties!.IsPersistent);
    }

    [Fact]
    public void SignInCookie_IsListedWithItsLifetime()
    {
        Assert.Equal(CookieRegister.SignInLifetime, CookieRegister.Find(".AspNetCore.Cookies")!.Lifetime);
        Assert.Equal(TimeSpan.FromDays(30), CookieRegister.SignInLifetime);
    }
}
