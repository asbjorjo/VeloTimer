# Info screens

`/d/{slug}` renders a facility info screen as one static HTML document (no Blazor circuit, app shell,
cookie banner or cookies), in the display's language and theme, with page 0 inline so it shows without script.
`display.js` (in the design tokens library, served at `/_content/VeloTime.Ui.Tokens/display.js`) polls `GET /bff/displays/{slug}/frame?page={n}` every `refreshSeconds` with `If-None-Match`
and swaps the frame only on 200, rotates pages on their durations, keeps the last content with an "offline since"
marker during outages (retrying with backoff up to 60 s; while offline it rotates only through frames it has
cached), and reloads after a save (`X-Display-Version`), when the frame answers VeloTime's own 404
(`application/problem+json` with `code` `displays.not_found`) and once a night between 03:00 and 04:00 display
time. Any other 404 counts as an outage. Before reloading it probes `GET /d/{slug}` and reloads only on a 200 or
a 402, 403 or 404 carrying `X-VeloTime-Display: 1` (set on the screen document and its message pages); otherwise it keeps the
last content, shows offline and tries again on a later poll, so a proxy error page never replaces the screen. The other anonymous BFF reads are `GET /bff/displays/{slug}/content`
(the Displays content JSON and ETag passed through, 304 on a match) and `GET /bff/displays/assets/{id}` (asset bytes
with the API's ETag, immutable caching, `nosniff` and the asset CSP). WebUI reads Displays without a token through
the `displays-anonymous` client, which does not retry and gives up after 8 s (the screen retries on its own
schedule). An unknown or disabled slug is a plain 404 page that retries every 5 minutes; a
Displays outage on first load is a 503 page that retries after 30 s. See
[docs/info-screens-plan.md](../info-screens-plan.md) and the `DisplayFrame` components in
`WebUI.Mud.Client/Components/Displays`; `node --test src/VeloTime.Platform.Test/DisplayScreen.test.mjs` (run in CI)
covers the script's timing rules and its poll, rotation and reload loop.

**Who can open.** Each facility can limit its screens to its own network addresses, to a secret link (`?k={key}`), or to
either (Admin → Info screens → Who can open; stored by Displays, [contract](../../api/displays-contract.md#screen-access)).
`UseDisplayAccess` checks the screen document, basic screen, content and frame routes, before the output cache, which holds
one copy for every viewer. Refused viewers get a `403` page that shows their address and retries every minute, or a
`403` problem `displays.restricted` for data, on which a running screen reloads onto that page. A change applies within
10 s; while Displays does not answer, the last known rule stays in force, and a screen without a known rule answers 503.
Screen images are not checked. The facility live stream is open to signed-in users (the Facilities map) and to screens that pass this rule.

WebUI takes the visitor's address from the entry the gateway appends to `X-Forwarded-For`, so the forwarded headers
middleware must run exactly once (`UseForwardedHeadersOnce`). Addresses only work where the gateway passes on visitors' own addresses (PROXY protocol from the load balancer, in the
infrastructure repository). Elsewhere every visitor seems to come from the load balancer and an address list shuts all
screens out, so the editor warns when it sees only a private address. The secret link works everywhere.

**Live track map.** A screen with a `trackMap` panel also loads `display-track.js`, which follows the facility live
stream at `GET /bff/facilities/{facilityId}/live?screen={slug}` (server-sent events, for signed-in users and screens) and moves the riders along the track
drawn from the layout outline. WebUI holds one stream per facility and replica to the Statistics API and fans it out
(`FacilityLiveRelay`); the gateway route has no request timeout. `webui.live.maxStreamsPerAddress` limits the streams per
client address and replica; set it only where the gateway sees visitors' own addresses. The layout needs an outline
(Admin → Facilities → layout), and the facility live timing. Design:
[docs/track-map-plan.md](../track-map-plan.md#live-track-map-on-an-info-screen); tests:
`node --test src/VeloTime.Platform.Test/DisplayTrack.test.mjs`.

**Challenges.** A `challenge` panel shows one [challenge](challenges.md) that counts the screen's facility: its ranking, or how
many have reached each goal and how far each rider is towards the last one. In a challenge with teams it can rank the teams instead of the riders, with the teams' own goals. The standings are stored about once a minute.
A screen reads those, and asks Statistics only for the riders' names, at most every 10 s per panel. When the challenge is over the panel shows the winners until an admin changes the screen,
also after the challenge is archived. A cancelled challenge leaves a message in the panel. Scripts are not needed, so it
looks the same on basic screens; the bars are SVG because the screen's content security policy refuses inline styles.

**Basic screens.** Kiosk browsers that do not run JavaScript use `/d/{slug}/b`: the server renders one page
as a complete document with no `<script>` and a `<meta http-equiv="refresh">` to the next page,
`/d/{slug}/b/{page}` (page 0 is `/d/{slug}/b`; pages 0–19 as for frames, wrapping around the
page count, 400 outside that range). Each page shows for its own duration when the display has several pages, else the
page reloads itself after `refreshSeconds`; every reload fetches fresh data. The clock shows the render time (HH:mm,
it does not tick) and "Updated" the composition time. Headers, CSP, `no-cache`, the `X-VeloTime-Display` marker and
the absence of cookies match the script screen; the 404 and 503 pages of a basic URL refresh back to
`/d/{slug}/b`. There is no offline marker: a failed reload shows whatever the browser shows, as v1 did. For
engines without container queries, every container-unit size in `velotime-display.css` (src/Ui.Tokens) is preceded by the same value in
viewport units (the screen document's frame is the viewport), custom properties and `var()` declarations take
container units only under `@supports (width: 1cqmin)`, and portrait screens stack columns with a
`@media (max-aspect-ratio: 999/1000)` rule scoped to `.vt-display-screen`; the admin preview keeps container units.
Tizen 4 TVs run Chrome 56: `.vt-display-body` keeps a zero flex basis, because that engine otherwise sizes the panels to
their content instead of the screen.
Screen addresses are short because TVs have clumsy on-screen keyboards. The earlier addresses `/display/{slug}`,
`/display/{slug}/basic` and `/display/{slug}/basic/{page}` answer a 302 redirect (query string kept, not permanent so a rollback cannot strand a TV) to the
short ones, so screens set up before the change keep working.
The editor's General tab shows the basic address with a copy button and an "Open basic screen" link, and the list's
row actions can open it.

Admins with the `Displays.Admin` policy (`displays.manage` on the platform, see [Access control](access-control.md)) manage screens under
**Info screens** in the admin rail. `/admin/displays` lists every screen with its address, facility, page count,
on/off state and last seen time (browser-local; "Online" within two minutes), filtered by facility and text, with
actions to edit, open the screen, duplicate (the copy starts turned off) and delete. `/admin/displays/{id}` edits
one screen in tabs (General, Header and footer, Pages with a panel drawer per slot, Images) and saves the whole draft
in one `PUT` with its version: a version conflict offers to reload the other admin's version or keep the draft and
save over it, and API validation errors show at the fields and in a summary. Images (PNG, JPEG, WebP, SVG up to
1 MB) are shared by all screens; an image in use cannot be deleted, and the editor lists the screens that use it.
Beside the tabs (below them on narrow screens) a live preview renders the unsaved draft with the screen's own
`DisplayFrame` in a box of the chosen resolution's aspect ratio (1920×1080 by default, 1280×720, 1366×768,
3840×2160, 1080×1920 portrait, 1024×768 or custom), composed by the Displays preview endpoint about half a second
after each change, with page stepping and an "Open screen" link. In WebAssembly rendering, Norwegian screen text in
the preview may fall back to English (the browser loads resources for the admin's own language only); the screen
itself always renders on the server. WebAssembly reaches the Displays admin API through the cookie-authenticated
BFF routes under `/api/admin/displays` (same paths and bodies as the API, antiforgery on writes, `no-store`, problem
`code`, `errors` and `displays` passed through); server rendering calls the API directly with the user's token.

**Dev seeds.** Bootstrap (AppHost `seed`, or the `velotime` chart with `bootstrap.enabled`, which runs it as a hook after all
schema migrations) adds three enabled Norwegian screens for Sola Arena in `Europe/Oslo` that recreate the v1 screens,
each only when its slug is absent, so admin edits survive later runs:
`/d/sola-laps` shows the 35 latest Lap results (time and speed);
`/d/sola-records` rotates five pages every 12 s (all time, today, this month, season and previous season), each
with the top 5 for Lap, 200m and 4000m and the top 3 lap totals ("Rundejeger"; v1's 3000m table does not fit the four
panel slots); and `/d/sola-lap-challenge` shows the top 24 in two columns, like v1's Sola 300, from a seeded challenge:
most laps at Sola Arena 24–31 December in Oslo (from 24 December 00:00 to 1 January 00:00; this year's from July, last
year's before July), with a goal of 300 laps, for everyone who rides. The challenge is added when it is absent. A
screen seeded before the challenge existed keeps its lap totals panel until an admin changes it or deletes the screen.
