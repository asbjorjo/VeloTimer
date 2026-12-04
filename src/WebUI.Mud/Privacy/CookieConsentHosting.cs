using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VeloTime.WebUI.Mud.Client.Privacy;

namespace VeloTime.WebUI.Mud.Privacy;

/// <summary>
/// <c>CookieConsent</c> configuration. Leave <see cref="Enabled"/> off until VeloTime writes its first
/// <see cref="CookieCategory.Optional"/> cookie; with nothing optional there is nothing to ask about.
/// </summary>
public sealed class CookieConsentOptions
{
    public const string Section = "CookieConsent";
    public bool Enabled { get; set; }
}

/// <summary>
/// ASP.NET Core's cookie policy with consent required: a server cookie not marked essential is dropped until the
/// visitor has agreed. Every cookie VeloTime writes today is essential or a chosen preference (see
/// <see cref="CookieRegister"/>), so nothing is dropped and no banner is shown; the policy guards future cookies.
/// </summary>
public static class CookieConsentHosting
{
    public static void AddVeloTimeCookiePolicy(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<CookieConsentOptions>().Bind(builder.Configuration.GetSection(CookieConsentOptions.Section));
        builder.Services.Configure<CookiePolicyOptions>(options =>
        {
            options.CheckConsentNeeded = _ => true;
            options.ConsentCookieValue = CookieRegister.ConsentGranted;
            options.ConsentCookie.Name = CookieRegister.ConsentCookie;
            options.ConsentCookie.Expiration = CookieRegister.ConsentLifetime;
            options.ConsentCookie.HttpOnly = true;
            options.ConsentCookie.SameSite = SameSiteMode.Lax;
            options.ConsentCookie.IsEssential = true;
            // MinimumSameSitePolicy stays Unspecified: the OIDC correlation and nonce cookies must stay
            // SameSite=None for Keycloak's form_post callback.
        });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICookieConsentSource, HttpCookieConsentSource>();
    }

    public static CookieConsentSnapshot Snapshot(HttpContext http, CookieConsentOptions options)
    {
        var value = http.Request.Cookies[CookieRegister.ConsentCookie];
        var granted = http.Features.Get<ITrackingConsentFeature>()?.HasConsent
            ?? value == CookieRegister.ConsentGranted;
        return new(options.Enabled, value is CookieRegister.ConsentGranted or CookieRegister.ConsentDeclined, granted);
    }

    public static void MapCookieConsentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(CookieConsentRoutes.Choose, async ([FromBody] CookieConsentChoice? choice, HttpContext http,
            IAntiforgery antiforgery, IOptions<CookieConsentOptions> options) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!options.Value.Enabled) return Results.NotFound();
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }
            if (choice is null) return Results.BadRequest();

            if (choice.Allow)
            {
                if (http.Features.Get<ITrackingConsentFeature>() is { } feature) feature.GrantConsent();
                else Write(http, CookieRegister.ConsentGranted);
            }
            else
            {
                // Remember the refusal as long as a consent, so the banner does not ask again, and remove what
                // the consent allowed.
                Write(http, CookieRegister.ConsentDeclined);
                foreach (var cookie in CookieRegister.Optional.Where(cookie => !cookie.Name.EndsWith('*')))
                    if (http.Request.Cookies.ContainsKey(cookie.Name)) http.Response.Cookies.Delete(cookie.Name);
            }
            return Results.Ok(Snapshot(http, options.Value) with { Chosen = true, Granted = choice.Allow });
        }).AllowAnonymous();
    }

    private static void Write(HttpContext http, string value) =>
        http.Response.Cookies.Append(CookieRegister.ConsentCookie, value, new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true,
            MaxAge = CookieRegister.ConsentLifetime
        });

    private sealed class HttpCookieConsentSource(IHttpContextAccessor accessor, IOptions<CookieConsentOptions> options) : ICookieConsentSource
    {
        // Meant for prerender; in a circuit the accessor returns the connection's request, whose cookies are
        // still the visitor's.
        public CookieConsentSnapshot? Read() =>
            accessor.HttpContext is { } http ? Snapshot(http, options.Value) : null;
    }
}
