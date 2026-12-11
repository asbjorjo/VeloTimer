# VeloTime Keycloak theme

The `velotime` login theme gives Keycloak's sign-in, registration, password and account-linking pages the VeloTime
look: the dark app bar with the brand and track stripe, the "Track lines" colours, Inter and Barlow Semi Condensed,
light and dark mode from the browser, and English or Norwegian (bokmål).

## How it is built

- `velotime/login/` is a Keycloak theme with `parent=keycloak.v2`. It overrides no templates: Keycloak's own
  PatternFly 5 pages are restyled by `resources/css/velotime.css`, and `messages/` sets the VeloTime wording.
  Keeping the templates means a Keycloak upgrade brings its page changes with it.
- `velotime-tokens.css` and the fonts come from `src/Ui.Tokens` when the project builds (`resources/vt/`), so the
  sign-in pages follow WebUI colour changes. `KeycloakThemeTests` checks that the stylesheet only uses tokens that exist.
- `resources/js/velotime.js` links the VeloTime brand to the app's home page, as in the WebUI, when the WebUI client
  (`velotime.webui`) starts sign-in. Home is the origin of its `redirect_uri`; or, since the WebUI sends its request by
  PAR (the URL has only `client_id` and `request_uri`), the referring page's origin, which needs the realm's
  Referrer-Policy header at `strict-origin-when-cross-origin` (Keycloak's default `no-referrer` drops it); or else the
  Keycloak host without `auth.` (auth.veloti.me → veloti.me). It is kept for the tab in sessionStorage because later
  pages (registration, password reset) lose the query. Other clients get no link.
- Strava sign-in (Keycloak's generic OAuth 2.0 provider, which has no logo) shows the unmodified Strava mark in Strava
  orange `#FC5200` (Strava API brand guidelines) in place of Keycloak's generic icon.
- Norwegian is the locale `nb`, because the WebUI sends `ui_locales=nb-NO` and browsers send `nb-NO`/`nb`, which
  Keycloak's own `no` locale does not match. `messages_nb.properties` is Keycloak's `messages_no.properties`
  (Apache License 2.0) with VeloTime wording and the texts Keycloak lacks in Norwegian; missing keys fall back to English.

## The image

`dotnet publish /t:PublishContainer` builds `ghcr.io/asbjorjo/velotime-keycloak:<version>` with the .NET SDK
container tooling, no Docker: the `quay.io/keycloak/keycloak:<KeycloakVersion>` base image with the theme in
`/opt/keycloak/themes/velotime`, Keycloak's user and its `kc.sh` entrypoint. The publish workflow pushes it with every
release, like the service images; CI builds it to a local archive on ready pull requests.

The image is not optimized (`kc.sh build` is not run), so the Keycloak CR sets `startOptimized: false` and Keycloak
applies its build options at startup. Raise `KeycloakVersion` together with the operator version in velotime-infra.

Deployments choose the theme on the realm (`loginTheme: velotime`, internationalization with `en` and `nb`); the
infra repository's Keycloak admin bootstrap job sets these on existing realms.

## Local development

Building the AppHost builds this project into `bin/themes/`, which the AppHost mounts into its Keycloak container.
The local realm import (`config/keycloak/realms/velotime-realm.json`) already selects the theme. After changing the
theme, build the project again and reload the page; Keycloak caches themes outside development mode only.
