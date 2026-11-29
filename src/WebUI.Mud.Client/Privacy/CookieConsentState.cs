namespace VeloTime.WebUI.Mud.Client.Privacy;

/// <summary>
/// The visitor's consent for <see cref="CookieCategory.Optional"/> cookies, as the server saw it on this request.
/// <paramref name="Enabled"/> is the <c>CookieConsent:Enabled</c> switch: while it is off, VeloTime never asks.
/// </summary>
public sealed record CookieConsentSnapshot(bool Enabled, bool Chosen, bool Granted)
{
    public bool ShouldAsk => Enabled && !Chosen;
}

/// <summary>
/// Reads the consent snapshot during prerender. Only the WebUI host registers one; components treat a missing
/// source, or no request (an interactive render), as "nothing to show" and rely on persisted state instead.
/// </summary>
public interface ICookieConsentSource
{
    CookieConsentSnapshot? Read();
}

/// <summary>Request and endpoint shared by the banner, the Privacy page and the BFF.</summary>
public sealed record CookieConsentChoice(bool Allow);

public static class CookieConsentRoutes
{
    public const string Choose = "/consent";
    public const string PersistKey = "velotime-cookie-consent";
    /// <summary>Relative to the document base; the WASM client's wwwroot is published at the app root.</summary>
    public const string ModulePath = "./consent.js";
}
