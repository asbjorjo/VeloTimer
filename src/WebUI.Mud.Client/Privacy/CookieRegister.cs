namespace VeloTime.WebUI.Mud.Client.Privacy;

/// <summary>Why a cookie exists. Only <see cref="Optional"/> cookies need the visitor's consent.</summary>
public enum CookieCategory
{
    /// <summary>Strictly necessary for a service the visitor asked for (sign-in, CSRF protection, the consent choice itself).</summary>
    Necessary,
    /// <summary>Remembers a choice the visitor made (language, theme, hidden notices). Exempt from consent.</summary>
    Preference,
    /// <summary>Anything else, such as analytics. Written only after consent; see docs/cookie-consent-plan.md.</summary>
    Optional
}

/// <summary>Who writes the cookie: the WebUI server, the browser script, or the identity provider on its own host.</summary>
public enum CookieWriter
{
    Server,
    Browser,
    IdentityProvider
}

/// <param name="Name">The cookie name, or a prefix ending in <c>*</c> for generated names.</param>
/// <param name="Lifetime">How long it lasts; <see langword="null"/> for the browser session.</param>
/// <param name="PurposeKey">The <c>SharedResource</c> key that explains the cookie to visitors.</param>
public sealed record CookieDefinition(string Name, CookieCategory Category, CookieWriter Writer, TimeSpan? Lifetime, string PurposeKey)
{
    public bool Matches(string cookieName) => Name.EndsWith('*')
        ? cookieName.StartsWith(Name[..^1], StringComparison.Ordinal)
        : string.Equals(Name, cookieName, StringComparison.Ordinal);
}

/// <summary>
/// Every cookie VeloTime sets. The Privacy page lists it and tests fail when the app writes a cookie that
/// is not here, so the list cannot drift. Add a cookie here in the same change that starts writing it.
/// </summary>
public static class CookieRegister
{
    public const string ConsentCookie = "velotime.consent";
    public const string ConsentGranted = "yes";
    public const string ConsentDeclined = "no";
    public static readonly TimeSpan ConsentLifetime = TimeSpan.FromDays(365);
    /// <summary>
    /// How long the sign-in cookie lasts without a visit. Each visit past half of it renews it, and the server-side
    /// ticket and token entries live as long, so people stay signed in across browser restarts. Keep it within
    /// Keycloak's offline session idle (30 days), which bounds the refresh token behind it.
    /// </summary>
    public static readonly TimeSpan SignInLifetime = TimeSpan.FromDays(30);

    public static IReadOnlyList<CookieDefinition> All { get; } =
    [
        new(".AspNetCore.Cookies", CookieCategory.Necessary, CookieWriter.Server, SignInLifetime, "CookiePurposeSignIn"),
        new(".AspNetCore.Correlation.*", CookieCategory.Necessary, CookieWriter.Server, TimeSpan.FromMinutes(15), "CookiePurposeSignInRoundTrip"),
        new(".AspNetCore.OpenIdConnect.Nonce.*", CookieCategory.Necessary, CookieWriter.Server, TimeSpan.FromHours(1), "CookiePurposeSignInRoundTrip"),
        new(".AspNetCore.Antiforgery.*", CookieCategory.Necessary, CookieWriter.Server, null, "CookiePurposeAntiforgery"),
        new("AUTH_SESSION_ID", CookieCategory.Necessary, CookieWriter.IdentityProvider, null, "CookiePurposeIdentityProvider"),
        new("KEYCLOAK_IDENTITY", CookieCategory.Necessary, CookieWriter.IdentityProvider, null, "CookiePurposeIdentityProvider"),
        new("KEYCLOAK_SESSION", CookieCategory.Necessary, CookieWriter.IdentityProvider, null, "CookiePurposeIdentityProvider"),
        new(ConsentCookie, CookieCategory.Necessary, CookieWriter.Server, ConsentLifetime, "CookiePurposeConsent"),
        new("velotime.language", CookieCategory.Preference, CookieWriter.Server, TimeSpan.FromDays(365), "CookiePurposeLanguage"),
        new("velotime-theme", CookieCategory.Preference, CookieWriter.Browser, TimeSpan.FromDays(365), "CookiePurposeTheme"),
        new("velotime-dark", CookieCategory.Preference, CookieWriter.Browser, null, "CookiePurposeDark"),
        new("velotime-sport", CookieCategory.Preference, CookieWriter.Browser, TimeSpan.FromDays(365), "CookiePurposeSport"),
        new("vt_hidden", CookieCategory.Preference, CookieWriter.Server, TimeSpan.FromDays(30), "CookiePurposeHiddenNotices"),
        new("vt_hidden_session", CookieCategory.Preference, CookieWriter.Server, null, "CookiePurposeHiddenNoticesSession"),
    ];

    public static CookieDefinition? Find(string cookieName) => All.FirstOrDefault(definition => definition.Matches(cookieName));

    public static IEnumerable<CookieDefinition> Optional => All.Where(definition => definition.Category == CookieCategory.Optional);
}
