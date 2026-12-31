# WebUI

The Blazor web app, its backend for frontend (BFF), and what the browser downloads.

## WebUI Backend for Frontend

The independent Profiles service stores signed-in language preferences in its
own schema in the existing `velotimedb` PostgreSQL database. It is separate from
Statistics display-name profiles and Keycloak account linking. Its authenticated API exposes
`GET /api/profiles/me/preferences` and
`PUT /api/profiles/me/preferences/language`; saved values are exactly `en` or
`nb-NO`, and a missing preference is returned as `null` without creating a row.
See [Profiles persistence and deployment](../../src/Module.Profiles/README.md) for
database, migration ordering, Helm Secret, and API deployment requirements.

`WebUI.Mud` hosts the browser API and owns backend service discovery, aggregation,
Keycloak access, and token refresh. `WebUI.Mud.Client` uses the same service
interfaces, with same-origin HTTP implementations in the browser. Interactive Auto
uses the existing server implementations during prerendering/server execution and
the HTTP implementations when WebAssembly runs. Access and refresh tokens are not
serialized into browser authentication state.

The Helm chart runs the WebUI as `Production` (`webui.environment`): errors go to `/Error` instead of the
developer exception page, and HSTS is sent. A cluster may set `Development` for the access token debug page. TLS ends
at the gateway, so the chart sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` and the WebUI takes the scheme from
`X-Forwarded-Proto`; without it, sign-in redirects would go to `http://`. The domain APIs and processors set no
environment and run as `Production`.

The browser downloads the WebAssembly runtime through `boot-resources.js` (Blazor's `loadBootResource`). During a
rollout, a page from a new pod can ask an old pod for a file that only the new release has. .NET fetches these files
with `force-cache`, so the browser would replay that 404 on every later visit; the script downloads a failed file
again past the browser's cache.

Public reads:

* `GET /api/facilities`
* `GET /api/facilities/{facilityId}/layouts`
* `GET /api/layouts/{layoutId}`
* `GET /api/statistics/best-results?facilityId=...&from=...&to=...`

The `StatisticsTable` component shows one fastest public result per statistics item
(the front page no longer shows its rolling last-30-days table, which was slow on large
histories; Hall of Fame covers best results). Each row includes the statistics profile
name, average speed in km/h, elapsed time, and facility name. Speed and elapsed
seconds display three decimal places; both columns are right-aligned. Hidden profiles and
results without a linked statistics profile are excluded before selecting winners.
Result processing does not currently populate profile links automatically; without
existing public profile links, the table is empty.

The reusable `StatisticsTable` component accepts optional `FacilityId`, `From`, and
`To` parameters. Omit the facility for all facilities and omit time bounds for
all-time results; signed-out visitors may only ask for recent whole days
([contract](../../api/statistics-public-contract.md#signed-out-callers)). Bounds filter result completion time in UTC, with an inclusive
`From` and exclusive `To`; a supplied range must have `From < To`. Equal durations
are resolved by earliest completion time, then result ID. Items without eligible
results are omitted. The Statistics API exposes the same best-results route and
filters; the WebUI BFF resolves facility names without exposing backend services
to the browser. The table distinguishes loading, empty data, and retryable errors.

Cookie-authenticated operations:

* `GET /api/facilities/{facilityId}/installations`
* `GET /api/timing/installations` and `GET /api/timing/installations/{id}`
* `PUT /api/timing/installations/{id}` with an `InstallationView` JSON body
* `GET /api/profile/username` and `GET /api/profile/accounts`
* `POST /api/profile/accounts/{provider}/link` with a JSON string containing a local
  or same-origin redirect URI
* `DELETE /api/profile/accounts/{provider}`

API authentication failures return HTTP 401/403 instead of HTML login redirects.
Login, logout, password changes, and provider challenges remain full-page
`/authentication/...` operations. Before a browser mutation, the HTTP handler
fetches `GET /api/antiforgery`, then sends its JSON string token in `X-CSRF-TOKEN`.
Mutations without a valid token are rejected. BFF responses are marked `no-store`.
For upstream mutations that require no response body, the BFF accepts any HTTP
200–299 status while preserving its existing browser-facing response codes.
Calls requiring a DTO still require a valid response body. Non-success responses
continue through the existing error handling.

Run the application through the Aspire AppHost for service discovery and its
Redis, Keycloak, and domain API dependencies. Focused boundary tests run with:

```sh
dotnet test src/VeloTime.Platform.Test/VeloTime.Platform.Test.csproj --filter FullyQualifiedName~WebUiBffTests
```

## Output caching

The busy public reads are output cached in WebUI (`src/WebUI.Mud/Caching/PublicOutputCache.cs`). The store is
FusionCache's output cache store on a FusionCache instance of its own (`WebUiOutputCache`: memory, the shared Valkey
`cache` connection and the Redis backplane, keys under `velotime:webui:output:`), the same HybridCache stack the
modules use, so every replica reuses a response and the middleware runs concurrent misses for one key once. Each key holds the scheme, host, path, every query value and the
WebUI build, so the old and new release never serve each other's markup during a rollout.

| Policy | Routes | Lifetime | Signed-in requests |
| --- | --- | --- | --- |
| `public-displays` | `/d/{slug}`, `/d/{slug}/b[/{page}]`, `/bff/displays/{slug}/content`, `/bff/displays/{slug}/frame` | 10 s | cached (screens never use the viewer's grants) |
| `public-display-assets` | `/bff/displays/assets/{id}` | 10 min | cached |
| `public-live-statistics` | `/api/statistics/lap-totals`, `/best-results`, `/activity` | 15 s | not cached |
| `public-statistics` | `/api/statistics/hall-of-fame`, `/hall-of-fame/categories`, `/public/discovery` | 60 s | not cached |
| `public-facilities` | `/api/facilities`, `/facilities/visible`, `/facilities/map`, layouts, `/api/maps/basemaps` | 60 s | not cached |

Only GET or HEAD 200 responses without `Set-Cookie` and without an `Authorization` header are stored. Signed-in
visitors bypass the statistics and facility policies because their grants can show facilities anonymous visitors do
not see. Blazor pages are never cached: they vary by the theme, language and sport cookies.

When a display route stores its response it asks Displays for the full content instead of forwarding
`If-None-Match` (a 304 is never stored, and kiosks all send one); the middleware then answers matching kiosks with 304
from the cache. Admin edits and new results therefore reach screens and public pages up to one lifetime later, and
Displays' per-display "last seen" is refreshed at least once per lifetime while any screen polls. Valkey reads and
writes time out after a second, writes run in the background, and after a Valkey or backplane failure FusionCache's
circuit breakers keep the cache on its memory level for 30 s.

## Browser libraries

Browser libraries that WebUI serves (today MapLibre GL JS for the track maps) are npm packages pinned in
[package.json](../../src/WebUI.Mud.Client/package.json). Building `WebUI.Mud.Client` runs `npm ci` when
`package-lock.json` changes and copies the served files into `wwwroot/lib/` (git-ignored), so every machine that
builds WebUI, CI and release runners included, needs Node.js and npm. Dependabot opens weekly `build(deps)` PRs for
them; to update by hand, run `npm install maplibre-gl@<version>` in that folder and commit both files.

## Features in testing

A feature that is live but not finished gets a **Beta** banner with a **Report a bug** link. Features are marked in code,
in [BetaFeatures.cs](../../src/WebUI.Mud.Client/Beta/BetaFeatures.cs):

- **Whole pages:** give the feature its paths. The layout shows the banner on those pages and every page below them.
- **Part of a page:** leave the paths out and put `<BetaBanner Feature="BetaFeatures.X" InSection="true" />` in that part.

Add the name shown on the banner to both resource files. When the feature is finished, remove its entry and any
`<BetaBanner>` that uses it. Either change reaches users with the next release.

**Report a bug** opens a form in VeloTime, so nobody needs a GitHub account. The user says what happened; the feature,
page, version, language, browser and window size are added. The Notifications service stores the report with the user's
name (table `notifications.bug_report`, at most 10 a day from one user) and shows platform admins a notice for 7 days, or
until the report is handled.

Platform admins read the reports under **Admin → Bug reports**. **Create GitHub issue** opens the
[bug report form](../../.github/ISSUE_TEMPLATE/bug-report.yml) on GitHub filled in from the report
([BugReportLinks.cs](../../src/WebUI.Mud.Client/Beta/BugReportLinks.cs)). Issues are public, so the user's name, ids, invite
tokens and the query string are left out; check the user's own text before you submit. GitHub reads the form from
`master`: a change to it works from the next stable release.

## Design tokens

Colours, fonts and the theme switcher live in the framework-free `VeloTime.Ui.Tokens` library
([src/Ui.Tokens](../../src/Ui.Tokens/README.md)), so a future display host or a Tizen screen app can share them without
MudBlazor. WebUI's `velotime.css` styles pages and the Components/Ui set with its `--vt-*` custom properties only
(never `--mud-palette-*`), and `VeloTimeTheme` builds the MudBlazor palette from `VeloTimePalette`, which a test keeps
identical to `velotime-tokens.css`. The library is packed and published with the other packages on each release.

The Keycloak sign-in pages use the same tokens through the `velotime` login theme in
[src/Keycloak.Theme](../../src/Keycloak.Theme/README.md). Each release also pushes `ghcr.io/asbjorjo/velotime-keycloak`,
the Keycloak image with that theme; velotime-infra pins its tag in the Keycloak CR and selects the theme on the realm.

## Profile display preferences

Signed-in users can independently choose distance, speed, and time display preferences under
**Profile → Units and time**. Distance is shown in metres or feet; speed in
km/h, mph, or m/s. Time can use the browser zone, UTC, or a selected named IANA
zone. Browser time follows the current device zone detected after the page becomes
interactive; it is not a persisted fixed offset. A named zone is saved by its IANA
ID. Anonymous viewers use metres, km/h, and browser time.

Dates, timestamps, and calendar/time inputs follow the resolved UI language by
default, independently of the time zone. **Date and time format** can instead
persist browser format, English, or Norwegian Bokmål. Choosing **Follow UI
language (default)** clears that override; later language changes then update the
date/time format too. Numeric formatting continues to use the browser locale.

These choices affect presentation only: backend times remain UTC and quantities
remain SI (including distances in metres). Public statistics speed values on the
wire remain km/h for samples, public results, and best-results APIs. Public
`minSpeed`/`maxSpeed` query values and shareable URLs are canonical km/h even when
entered in another display unit; the UI converts the entry at the presentation
boundary. Durations and rolling observation windows
are unchanged.

Registration calendar dates and ownership date filters use the selected zone. A
registration date is inclusive; its end is the start of the following calendar
day, exclusive. Day boundaries follow zone rules, so DST days need not be 24 hours.
Date filters retain their selected zone and UTC interval if preferences later change.
