// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Localization;

namespace VeloTime.WebUI.Mud;

public class OidcEvents : OpenIdConnectEvents
{
    private readonly IUserTokenStore _store;

    private readonly NewRiderProfile _newRider;

    public OidcEvents(IUserTokenStore store, NewRiderProfile newRider)
    {
        _store = store;
        _newRider = newRider;
    }

    public override async Task RedirectToIdentityProvider(RedirectContext context)
    {
        var language = context.HttpContext.Features.Get<IRequestCultureFeature>()?
            .RequestCulture.UICulture.Name;
        if (language is "en" or "nb-NO")
        {
            context.ProtocolMessage.SetParameter("ui_locales", language);
        }

        var action = context.Properties.GetParameter<string>("kc_action");

        if (action != null)
        {
            var token = await context.HttpContext.GetTokenAsync("access_token");
            if (token != null) context.ProtocolMessage.AccessToken = token;
            context.ProtocolMessage.SetParameter("kc_action", action);
        }

        await base.RedirectToIdentityProvider(context);
    }

    public override async Task TicketReceived(TicketReceivedContext context)
    {
        // A persistent cookie survives closing the browser or the phone dropping the tab; without it every new
        // browser session meant signing in again. The cookie handler sets the expiry from ExpireTimeSpan.
        context.Properties!.IsPersistent = true;
        // Here rather than in TokenValidated: the userinfo claims, which can hold the name, are in by now.
        await _newRider.EnsureAsync(context.HttpContext, context.Principal!);
        await base.TicketReceived(context);
    }

    public override async Task TokenValidated(TokenValidatedContext context)
    {
        var exp = DateTimeOffset.UtcNow.AddSeconds(double.Parse(context.TokenEndpointResponse!.ExpiresIn));

        await _store.StoreTokenAsync(context.Principal!, new UserToken
        {
            AccessToken = AccessToken.Parse(context.TokenEndpointResponse.AccessToken),
            AccessTokenType = AccessTokenType.Parse(context.TokenEndpointResponse.TokenType),
            RefreshToken = RefreshToken.Parse(context.TokenEndpointResponse.RefreshToken),
            Scope = Scope.Parse(context.TokenEndpointResponse.Scope),

            // The clientid isn't always returned from the protocol response.
            // Either get it from IOptions<OpenIdConnectOptions> or hard code it like below. 
            ClientId = ClientId.Parse(context.TokenEndpointResponse.ClientId ?? "interactive.confidential.short"),
            IdentityToken = IdentityToken.Parse(context.TokenEndpointResponse.IdToken),
            Expiration = exp,
        });

        await base.TokenValidated(context);
    }
}
