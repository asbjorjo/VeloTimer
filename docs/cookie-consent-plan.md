# Cookie consent plan

Approved by the owner on 2026-11-29: ship phases 1 and 2, build phase 3 but keep it disabled.
The full discussion is in the project's Claude Doc "GDPR cookie consent plan".

## Summary

VeloTime does not need a consent banner today. Every cookie it sets is either strictly necessary or a
preference the visitor sets with an explicit choice. Both are exempt from consent under the Norwegian
cookie rule (ekomloven § 3-15, implementing ePrivacy article 5(3)), following the Article 29 Working
Party's Opinion 04/2012 on cookie consent exemption (user-interface customisation cookies).

The consent mechanism is ASP.NET Core's built-in cookie policy (`UseCookiePolicy`,
`ITrackingConsentFeature`). It is part of the shared framework, so there is no NuGet dependency.
Third-party Blazor consent packages were rejected: they ship their own styling and look unmaintained.

## Cookie register

[`CookieRegister`](../src/WebUI.Mud.Client/Privacy/CookieRegister.cs) is the single list of every cookie
VeloTime writes, with its category (`Necessary`, `Preference`, `Optional`), writer, lifetime and the
resource key that explains it. The Privacy page renders it, and
[`CookiePolicyTests`](../src/VeloTime.Platform.Test/CookiePolicyTests.cs) fail when the app writes a cookie
that is not listed. Add a cookie to the register in the same change that starts writing it.

| Cookie | Category | Lifetime |
| --- | --- | --- |
| `.AspNetCore.Cookies` | Necessary | Session |
| `.AspNetCore.Correlation.*`, `.AspNetCore.OpenIdConnect.Nonce.*` | Necessary | 15 / 60 minutes |
| `.AspNetCore.Antiforgery.*` | Necessary | Session |
| Keycloak `AUTH_SESSION_ID`, `KEYCLOAK_IDENTITY`, `KEYCLOAK_SESSION` | Necessary | Session |
| `velotime.consent` | Necessary | 365 days, only after a choice |
| `velotime.language` | Preference | 365 days |
| `velotime-theme` | Preference | 365 days |
| `velotime-dark` | Preference | Session (written on every visit, so it must not persist) |
| `vt_hidden` | Preference | 30 days |
| `vt_hidden_session` | Preference | Session |

## Phase 1: guardrail (shipped)

- `CookiePolicyOptions.CheckConsentNeeded = _ => true`: a server cookie not marked `IsEssential` is dropped
  until the visitor has consented. Auth, OIDC correlation/nonce and antiforgery cookies are marked essential
  explicitly. `MinimumSameSitePolicy` stays unspecified because the OIDC correlation cookies need
  `SameSite=None` for Keycloak's `form_post` callback.
- `app.UseCookiePolicy()` runs before authentication, localization and antiforgery.
- `theme.js` writes `velotime-dark` as a session cookie; `velotime-theme` keeps its one-year lifetime because
  it is only written when the visitor picks a theme.
- The policy only sees cookies the server writes. `theme.js` cookies are covered by the register test instead.

## Phase 2: Privacy page (shipped)

`/about/privacy` lists what VeloTime stores for signed-in riders, the cookie register, data rights, the
contact address (`PrivacyContact.Email`) and Datatilsynet as the supervisory authority. English and Norwegian.

## Phase 3: consent banner and settings (built, disabled)

Switched by `CookieConsent:Enabled` (default `false` in `appsettings.json`). Turn it on together with the
first `Optional` cookie, such as analytics; with nothing optional there is nothing to ask about.

- `CookieConsentBanner` sits in `MainLayout` under the notification banner. It shows only when consent is
  enabled and the visitor has not chosen. Two equal outlined buttons, "Only necessary" and "Allow", no close
  button and no pre-ticked options. The snapshot comes from the request during prerender and is handed to the
  interactive runtime through `PersistentComponentState`, so there is no flash.
- `POST /consent` (`{ "allow": bool }`, antiforgery header) grants consent through `ITrackingConsentFeature`
  or writes `velotime.consent=no` and deletes optional cookies. Both choices last 365 days. While consent is
  disabled the endpoint returns 404.
- A failed save keeps the banner open with one inline line; optional cookies stay off.
- The Privacy page shows a switch and a status chip to change or withdraw the choice.
- Not built: keeping the choice in Profiles for signed-in riders. The choice lives in the browser cookie
  only; add a Profiles field if cross-browser sync is wanted when consent is enabled.
- UI check: run the `DisplaySettingsBrowserHostTests` harness with `VELOTIMER_HARNESS_CONSENT=1`.
