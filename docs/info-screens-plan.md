# Facility info screens

Status: approved plan; phases 1 to 5 are implemented: the backend (composition, caching, content endpoint, last
seen, see [api/displays-contract.md](../api/displays-contract.md#composed-content)), the WebUI screen
(`/display/{slug}`, `DisplayFrame`, `display.js`), the admin pages (`/admin/displays` and the editor with its live
preview, see the [info screens guide](guides/info-screens.md)) and the Bootstrap seeds `sola-laps`, `sola-records` and
`sola-lap-challenge` (its "Dev seeds" section). The phase 5 check on a real screen in the dev cluster remains for the
owner after deploy. Decisions confirmed by the owner on 2026-11-29.

## Summary

Build info screens as a new **Displays** module (its own API, schema and Helm subchart, shaped like Notifications) that stores screen setups and composes their content, with the screens themselves rendered by WebUI at `/display/{slug}`. Admins edit each screen's header, footer and pages of panels in the redesign's admin UI, with a live preview at preset resolutions.

- **Parity with v1:** latest results, period leaderboards (today, month, season, all-time), lap and distance leaderboards, and fixed-window challenges like Sola 300, plus rotation between pages.
- **New:** everything is configured in the UI instead of code, any facility can have screens, headers and footers carry uploaded logos and text, and the screen keeps showing its last content when the network drops.
- **Preview:** the editor renders the draft with live data inside a frame sized to 1920×1080, 1280×720, 1080×1920 portrait and other presets. This reuses the screen's own components, so it is cheap.
- **Statistics** gets three anonymous read endpoints (latest, leaderboard, lap totals) scoped to a facility and period. Nothing else in the backend changes.

Surveyed `master` (v1) and `v2` at 2.1.0-alpha.90 on 2026-11-29.

## What v1 does today

v1 has three Razor Pages under `VeloTimerWeb.Api/Pages/InfoScreen/` on `master`, sharing one hard-coded layout. Everything (items, periods, logos, the Sola Arena slug, Norwegian titles) lives in code.

| Screen | Route | Shows | Refresh |
| --- | --- | --- | --- |
| LapTimes | `/InfoScreen/LapTimes/{track}/{label}` | 35 latest results for one item: rider, split (100 m for 200m, when the item has two intermediates), time, speed | Full reload every 10 s |
| Records | `/InfoScreen/Records/{track}/{period}` | Top 5 per item for Runde, 200m, 3000m, 4000m, plus "Rundejeger" (top 3 by laps and km). Periods: all-time, today, this month, season (Sep–Mar), previous season | Redirects to the next period every 12 s, so it rotates |
| Sola300 | `/InfoScreen/Sola300` | Lap count leaderboard, 24 riders in two columns, counted from raw passings on the "Red" loop between 2025-12-24 and 2026-01-01, with a "Jule 200" title image | Full reload every 60 s |

The shared `_Layout.cshtml` has a 90 px header (Sola Arena logo left, title centre, an unused sponsor slot right) and a "© 2021 VeloTimer" footer. Only public riders are shown. There is no editing, preview or offline handling; a failed reload shows a browser error page on the screen.

## A new service: yes, for the data; no new frontend

A new `Module.Displays` service makes sense; a separate screen host does not. Screens are rendered by the existing WebUI.

**Why a module of its own**

- **It owns data nobody else owns:** screen setups, pages, panels and uploaded images. Putting them in Facilities would mix signage with course geometry and timing points; putting them in Statistics would mix presentation with derived results.
- **Its read path is different:** anonymous screens poll every 5–30 s around the clock. A dedicated API can compose one cached snapshot per screen and absorb that load, so ten screens cost the same Statistics queries as one.
- **The pattern is already paid for:** Notifications was added the same way (Api, Client, Interface, Migration, no Processor), so the cost is known: one Aspire project, one Helm subchart, one schema grant in velotime-infra.
- **No messaging needed:** it reads Statistics and Facilities over their HTTP clients and publishes nothing, so there is no topology change.

**Why not a separate screen frontend**

WebUI already has the theme, self-hosted fonts, `velotime.css`, localization, the Components/Ui set and the BFF. A second host would copy all of that. Rendering in WebUI also lets the admin preview use the exact same components as the screen.

Layout: `Module.Displays` (model, `displays` schema, migrations), `Module.Displays.Api`, `Module.Displays.Client`, `Module.Displays.Interface`, `Module.Displays.Migration`, tests in `Module.Displays.Api.Test`.

## Model

A display belongs to one facility and holds a header, a footer and an ordered list of pages; each page holds one to four panels and is shown for its own duration before the next.

| Table (`displays` schema) | Fields | Notes |
| --- | --- | --- |
| `display` | Id, FacilityId, Slug (unique), Name, IsEnabled, Theme (Light, Dark), Language (en, nb-NO), TimeZone (IANA, default Europe/Oslo), SeasonStartMonth, SeasonEndMonth, RefreshSeconds (5–120, default 10), Header, Footer, Version, UpdatedAtUtc, UpdatedBy | Header and Footer are owned JSON columns. Version guards concurrent edits with a 409, as the notification editor does |
| `display_page` | Id, DisplayId, Order, Title (optional, replaces the header title while shown), DurationSeconds (5–300), Layout (Single, TwoColumns, ThreeColumns, Grid2x2) | One page means no rotation |
| `display_panel` | Id, PageId, Slot, Kind, Title, Settings (JSON per kind) | Settings are validated per kind on save |
| `display_asset` | Id, Name, ContentType, Bytes, Width, Height, Sha256, UploadedAtUtc | PNG, JPEG, WebP or SVG, at most 1 MB, stored in PostgreSQL. No object storage exists in velotime-infra, and a few logos do not justify one |

**SVG.** SVG is required (owner decision). It is sanitized on upload: `script` and `foreignObject` elements, `on*` event attributes, `javascript:` URLs and any external reference (`href`/`xlink:href` outside `#fragment` or `data:` raster images, external stylesheets, `@import`) are removed, and a file that is not well-formed XML or has no usable `viewBox` or size is refused. Width and height are taken from the `viewBox`. Screens and the editor always show assets through `<img>`, where SVG script never runs. The asset route serves every asset with `X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:`, so opening an SVG directly cannot run script either.

**Header:** left image, centre title text or title image (the Jule 200 case), optional subtitle, right image (sponsor), optional clock. **Footer:** free text, an optional strip of up to six sponsor images, "Updated hh:mm:ss", and a "VeloTime" mark that can be hidden. Both can be turned off for a full-bleed screen.

**Panel kinds**

| Kind | Settings | v1 equivalent |
| --- | --- | --- |
| Latest results | item, rows (5–40), columns (time, speed or pace, split, clock time), highlight results newer than N s | LapTimes |
| Leaderboard | item, period, rows (3–25), one row per rider by best time, columns | Records tables |
| Lap totals | period, measure (laps or distance), rows (3–48), split over 1–3 columns | Rundejeger, Sola300 |
| Activity | period; tiles for riders on track now, sessions, riders, distance | new, uses the existing `/activity` |
| Text | short formatted text (bold, italic, line breaks) | new, for announcements |
| Image | an asset, fit or fill | new, posters and sponsors |

**Periods:** Today, This week, This month, Season (start and end month set on the display, default September to March), Previous season, All time, Last N days, and Custom period (`fixedWindow`: start and end date, each with an optional time of day, for challenges like Sola 300; without an end time the whole end date is included). Periods resolve to UTC bounds on the server at request time, using the display's time zone.

## Data from Statistics

Statistics gets three anonymous endpoints under `/public/facilities/{facilityId}/`, all counting only valid entries of public riders. Existing endpoints don't fit: `/public/results` needs a configuration ID and pages chronologically, `/hall-of-fame` is all-time and keyed by English item names, and `/best-results` returns one winner per item.

| Endpoint | Returns | Notes |
| --- | --- | --- |
| `GET latest?itemId&limit` | Newest entries for the item across all its configurations at the facility: profile name, duration, speed (m/s), distance, end time, optional split durations | Splits come from Multi contributors; no split column for Simple items |
| `GET leaderboard?itemId&from&to&limit` | Best entry per rider in the window, competition ranks (1, 1, 3), deterministic tie order (duration, end time, id) | Same ranking rules as Hall of Fame |
| `GET lap-totals?from&to&limit&measure` | Valid entry count and summed `DistanceMetres` per rider for the facility's lap item | The lap comes from the facility's layout (multi-sport plan, phase 1): the configuration from the layout's lap line to itself |

All values are SI and UTC per AGENTS.md; the screen converts to km/h or pace. Limits cap at 50. Each endpoint gets PostgreSQL tests for ranking, ties, private riders and windows, and the OpenAPI document and contract file are regenerated in the same commit.

Displays caches each composed panel in the shared Valkey cache for `min(RefreshSeconds, 10 s)`, keyed by display version and panel, so many screens and the preview share one query.

## Screens, refresh and preview

Screens are static server-rendered pages with a small polling script, not interactive Blazor. A kiosk browser left on for weeks should not hold a WebSocket circuit that drops and shows a reconnect overlay.

1. The screen opens `/d/{slug}` in WebUI (short for TV on-screen keyboards; the earlier `/display/{slug}` redirects there). The page is excluded from interactive routing and has no app shell, notification bell or cookie banner; it uses `velotime.css`, the display's theme and language.
2. `display.js` fetches the current page's HTML fragment from a WebUI BFF route every `RefreshSeconds`, with an ETag, and swaps it in only when it changed. It advances pages on their durations.
3. WebUI asks the Displays API for the composed snapshot; Displays reads the cache or calls Statistics and Facilities. WebUI output caches the screen, frame and content responses for 10 s in Valkey ([output caching](guides/webui.md#output-caching)), so many screens on one display cost one Displays read and one render per window.
4. If a fetch fails, the screen keeps the last content and shows a small "offline since hh:mm" marker in the footer. It retries with backoff up to 60 s.
5. The page reloads itself when the display's Version changes (an admin saved) and once a night, to pick up new releases. It also reloads on the frame route's own 404 (`displays.not_found`), never on another 404. Before any reload it probes `/d/{slug}` and reloads only on a 200 or a 404 carrying `X-VeloTime-Display: 1`, so a proxy or ingress error cannot leave a script-less error page on the screen; otherwise it keeps the content, shows offline and tries again later.

**Basic screens** (added after phase 5, for kiosk browsers without JavaScript, as v1 used `<meta http-equiv="refresh">`):
`/d/{slug}/b` (earlier `/display/{slug}/basic`, which redirects) renders page 0 server-side with no script and a meta refresh to `/d/{slug}/b/{n}`,
after that page's duration (several pages) or `RefreshSeconds` (one page). The clock is the render time and does not
tick, and there is no offline marker. The screen CSS gives every container unit a viewport-unit fallback and a media
query for portrait stacking, so browsers without container queries still scale the full-viewport screen. No API or data
change; see the [info screens guide](guides/info-screens.md).

A basic screen reloads the whole document on every page turn, so it has no previous content to keep. WebUI therefore
keeps the last content each slug rendered (screen documents and frames, in process, 12 h, forgotten on a 404) and,
when the Displays read fails or times out, renders that instead of the unavailable page; the next page turn tries
Displays again. A slug WebUI never rendered still gets the unavailable page. The script screen document falls back the
same way. Facilities visibility reads wait at most 2 s for Facilities once a snapshot is known, then use it, so a
slow Facilities cannot hold Displays or Statistics past the screens' timeouts.

**Asset caching.** Screen pages (including the 404, 402 and 503 pages) link the fingerprinted stylesheet and script
URLs (`velotime.{hash}.css`) that MapStaticAssets serves as `immutable` for a year; the plain URLs are `no-cache` and
would make every basic-screen page turn revalidate each file. The screen document itself stays `no-cache`, so a deploy
brings in the new files. `StaticAssetUrls` resolves the URLs from the asset collection the Razor component endpoints
carry, because `HtmlRenderer` has no `@Assets`.

A disabled or unknown slug returns 404 with a plain VeloTime page. Every fetch records "last seen" per display in the cache, so admins can see that a screen is alive.

**Layout that scales.** The frame root is a CSS size container and all display sizes use container units (`cqh`, `cqw`), so text and rows scale with the screen instead of breakpoints. Rows that don't fit are cut, never scrolled. New classes go in `velotime.css` as `vt-display-*`; no inline styles.

**Preview.** The admin editor renders the same `DisplayFrame` component with the unsaved draft, inside a box with the chosen preset's aspect ratio scaled to fit the editor. Because sizes are container units, a 1920×1080 frame shown at 640×360 looks the same, just smaller. The draft is posted to a Displays preview endpoint that composes it with live data without saving. Presets: 1920×1080 (default), 1280×720, 1366×768, 3840×2160, 1080×1920 portrait, 1024×768, plus custom. A "Step pages" control previews the rotation. An "Open screen" link opens the saved display in a new tab.

**Who can open** (owner decision 2026-12-24). A facility can limit its screens to its fixed network addresses, with a
secret link for sites without one. The rule belongs to the facility, not the screen, and an address or the key is
enough. WebUI enforces it because only WebUI sees the viewer's address, ahead of the output cache. Signed-in admins get no
exception: the script screen polls without credentials, and the editor's preview shows the screen from anywhere. The
results on the screens are public elsewhere in VeloTime, so this limits the screens, not the data. See the
[info screens guide](guides/info-screens.md).

## Admin UI

Info screens get a new entry in the admin side rail, built only from Components/Ui and `velotime.css` classes, with strings in both resource files ("Info screens" / "Infoskjermer").

- **`/admin/displays`:** `PageHeader` with "New screen", `FilterBar` by facility, `AdminTable` with name, facility, slug, pages, `StatusChip` for enabled and last seen, `RowActions` (edit, open, duplicate, disable, delete).
- **`/admin/displays/{id}`:** tabs General, Header and footer, Pages, Images, with the preview pinned beside them on wide screens and below on narrow ones. Save is one atomic PUT with the Version; `UnsavedChangesTracker` warns on leave.
    - General: name, facility, slug, enabled, theme, language, time zone, refresh, season months.
    - Header and footer: the fields from the model, image pickers from the Images tab.
    - Pages: ordered cards with move up and down, layout and duration; a panel opens in `EditorDrawer` with kind-specific fields. Item pickers list the facility's statistics items only.
    - Images: upload (PNG, JPEG, WebP, SVG), rename, delete (refused while in use, listing where). A sanitized SVG shows a note when elements were removed.
- **Permissions:** a new `Displays.Admin` policy in `AdministrationAuthorization`, with its own Keycloak role. Facility deletion checks Displays through a `/references/facilities/{id}/dependencies` endpoint, as it does for Statistics.
- **Seeds:** Bootstrap creates dev displays matching v1: Latest laps, Records (5 rotating period pages) and a Lap challenge, for Sola Arena.

## Sport, time zones and privacy

- **One sport per facility** ([multi-sport plan](multi-sport-plan.md), PR #207) makes this simple: a display is bound to a facility, so it shows one sport at any instant. Labels (rider, skater), the metric (speed or pace) and the default lap item come from the facility's current sport. Item pickers apply the item sport filter. If a facility changes sport, panels with mismatched items are hidden on screen and flagged in the editor. Until multi-sport phase 3 lands, screens use the cycling wording.
- **Time zones:** "today" and "this month" must be facility-local, but facilities have no time zone yet (#206). The display carries its own `TimeZone` (IANA, default Europe/Oslo), removed when #206 adds it to the facility. Bounds are still sent to Statistics as UTC.
- **Privacy:** screens show only public riders, as v1 did and as every v2 public page does. The cookie register gets no new entry, since the screen sets no cookies.
- **Alpha stance:** v1 screens are not migrated; the seeds recreate them. No compatibility routes for the old `/InfoScreen/...` URLs.

## Phased rollout

Six PRs into `v2`, each leaving the system working. Phases 1 and 2 can run in parallel; 3 needs both; 4 needs 3.

1. **Phase 0: docs.** This plan.
2. **Phase 1: Displays module.** Model, migration, admin CRUD and asset endpoints (including SVG sanitizing and the asset response headers), preview endpoint stub, `Displays.Admin` policy, Aspire wiring, Helm subchart `module-displays-api`, velotime-infra values and schema grant (both repos together).
3. **Phase 2: Statistics queries.** `latest`, `leaderboard` and `lap-totals` with PostgreSQL tests, OpenAPI and contract updates.
4. **Phase 3: screens.** Composition and caching in Displays, public snapshot endpoint with ETag, WebUI `/display/{slug}` page, `DisplayFrame` and panel components, `display.js`, `vt-display-*` classes, last seen.
5. **Phase 4: admin editor and preview.** List and editor pages, panel drawers, image uploads, resolution presets, references endpoint for facility deletion. Screenshots in project files.
6. **Phase 5: seeds and docs.** Bootstrap displays matching the three v1 screens, README section, dev cluster check on a real screen.

Sport-aware labels follow multi-sport phase 3 whenever it lands; nothing here waits for it.

## Decisions

The owner accepted every proposed answer on 2026-11-29, with one change: SVG images must be supported.

1. **Service split.** New Displays module, with rendering in WebUI.
2. **Time zone.** A display-level time zone until #206 adds one to facilities.
3. **Permissions.** A new `Displays.Admin` role.
4. **Private riders.** Left out, as in v1.
5. **Images.** PNG, JPEG, WebP and sanitized SVG, up to 1 MB, stored in PostgreSQL.
6. **Refresh.** Default 10 s, minimum 5 s.
7. **Splits.** Keep the split column for Multi items.
8. **Lap challenge source.** Count valid Lap entries, not raw passings on one loop.
