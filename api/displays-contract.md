# Displays API contract

Phases 1 and 3 (backend) of [docs/info-screens-plan.md](../docs/info-screens-plan.md): storage, admin CRUD, assets,
the saved configuration, and the composed content with live data (content endpoint, preview, caching, last seen); see
[Composed content](#composed-content). The OpenAPI
specification is [specs/displays.yaml](specs/displays.yaml); the NSwag client is
`Module.Displays.Client` (`AddDisplaysClient()`, service `module-displays-api`). DTOs and enums live in
`Module.Displays.Interface`, and the generated client uses them directly.

## Routes

| Route | Auth | Result |
| --- | --- | --- |
| `GET /api/displays/slug/{slug}` | anonymous | `PublicDisplayDTO`: the saved configuration of an enabled display. Unknown, disabled or malformed slug: 404 |
| `GET /api/displays/slug/{slug}/content` | anonymous | `DisplayContentDTO`: the composed content of an enabled display, `ETag` (strong) and `Cache-Control: no-cache`; 304 on a matching `If-None-Match`; 404 as above. Records last seen |
| `GET /api/displays/slug/{slug}/access` | anonymous | `DisplayAccessRuleDTO(networks, keySha256?, facilityId?)`: who may open an enabled display, see [Screen access](#screen-access); 404 as above |
| `GET /api/displays/assets/{id}` | anonymous | asset bytes; 304 on a matching `If-None-Match`; 404 when unknown |
| `GET /api/admin/displays?facilityId=` | `Displays.Admin` | `DisplaySummaryDTO[]` by name, only at facilities the caller manages, optionally for one facility, with `lastSeenUtc` |
| `POST /api/admin/displays` | `Displays.Admin` | 201 `DisplayAdministrationDTO`; body `DisplayDraftDTO` |
| `GET /api/admin/displays/{id}` | `Displays.Admin` | `DisplayAdministrationDTO` with pages, panels and `lastSeenUtc` |
| `PUT /api/admin/displays/{id}` | `Displays.Admin` | `DisplayAdministrationDTO`; body `UpdateDisplayRequest(expectedVersion, display)`. Replaces the whole display atomically; 409 on a stale version, 404 when the display was deleted meanwhile |
| `DELETE /api/admin/displays/{id}` | `Displays.Admin` | 204; pages, panels and asset uses cascade |
| `POST /api/admin/displays/{id}/duplicate` | `Displays.Admin` | 201 `DisplayAdministrationDTO`; body `DuplicateDisplayRequest(slug, name?)`; name defaults to "{name} (copy)"; the copy is always disabled |
| `POST /api/admin/displays/preview` | `Displays.Admin` | `DisplayContentDTO`: the draft validated, normalised (400 and asset checks as on create) and composed with live data; nothing is saved |
| `GET /api/admin/displays/facility-access/{facilityId}` | `Displays.Admin` | `FacilityScreenAccessDTO`; version 0, open to everyone, when never saved |
| `PUT /api/admin/displays/facility-access/{facilityId}` | `Displays.Admin` | `FacilityScreenAccessDTO`; body `UpdateFacilityScreenAccessRequest(expectedVersion, networks, useKey, newKey)`; 409 on a stale version |
| `GET /api/admin/displays/assets` | `Displays.Admin` | `DisplayAssetDTO[]` by name (no bytes) |
| `POST /api/admin/displays/assets` | `Displays.Admin` | 201 `DisplayAssetUploadDTO(asset, sanitized, removed)`; body `UploadDisplayAssetRequest(name, data, contentType?)` |
| `PUT /api/admin/displays/assets/{id}` | `Displays.Admin` | `DisplayAssetDTO`; body `RenameDisplayAssetRequest(name)` |
| `DELETE /api/admin/displays/assets/{id}` | `Displays.Admin` | 204, or 409 `displays.asset_in_use` with a `displays` extension listing `DisplayReferenceDTO(id, slug, name)` |
| `GET /api/displays/references/facilities/{id}/dependencies` | `Administration.References` | `DependencySummary(count, description)`: displays bound to the facility, for the facility deletion check |

`Displays.Admin` is an entry gate: it opens the admin routes when the caller holds `displays.manage` anywhere (a
`facility-admin` or `facility-display-admin` grant on a facility, `platform-admin`, or the `velotime-admin` realm
role); see [access-contract.md](access-contract.md#facility-scope-phase-2). Each handler then checks the facility:

- **Displays.** Reading, previewing, creating, updating, duplicating and deleting need `displays.manage` on the
  display's `facilityId`. Create and preview check the draft's facility; an update checks the current facility and,
  when the display moves, the target facility too; a duplicate stays at the source's facility. Every display has a
  facility (`facilityId` is required), so there are no facility-less displays to guard. The list returns only
  displays at facilities the caller manages, combined with the `facilityId` filter.
- **Shared images.** Images are one pool used by every screen, and nothing records which facility uploaded one. Any
  `Displays.Admin` holder may list and upload them, so facility display admins can add sponsor images. Renaming or
  deleting needs `displays.manage` on the platform, or on the facility of **every** display that uses the image; an
  unused image therefore qualifies, so a facility admin can clean up a mistaken upload. Otherwise the answer is 403
  before the in-use check, so a 409 never lists another facility's displays. Asset bytes stay anonymous.
- A failed check is 403 `displays.forbidden` (ids are not secret, so no 404 masking). A missing display is still
  404, because its facility is unknown.

Any Access grant opens `Administration.References`, which the facility lookup on save and the WebUI facility pickers
need. Policies live in `AccessPolicies` (`Module.Access.Interface`) and are registered by Module.Common
`AdministrationAuthorization`.

## Errors

- Validation failures return a `ValidationProblem` with `code: displays.invalid`, keyed by camelCase JSON path (for
  example `pages[0].panels[1].settings.rows`, `footer.sponsorAssetIds[2]`). Codes come from `DisplayRules`:
  `required`, `too_long`, `invalid`, `out_of_range`, `not_allowed`, `duplicate`, `too_many`, `end_before_start`,
  `taken` (slug in use), `not_found` (asset or facility). Upload codes for `data`: `empty`, `invalid` (not base64),
  `too_large`, `unsupported_type`, `malformed`, `not_svg`, `no_size`, `invalid_size`; for `contentType`: `mismatch`.
- Other failures return ProblemDetails with a `code` extension: `displays.forbidden` (403), `displays.not_found` (404),
  `displays.version_conflict` (409), `displays.asset_in_use` (409), `displays.dependency_unavailable` (503, the
  Facilities lookup failed; nothing was saved).
- Unknown enum codes in a request body are a 400 from the JSON reader.

## Model

Enums travel as string codes: theme `light`/`dark`; language `en`/`nb-NO`; layout `single`, `twoColumns`,
`threeColumns`, `grid2x2`; panel kind `latestResults`, `leaderboard`, `lapTotals`, `activity`, `conditions`, `text`, `image`,
`trackMap`, `challenge`; challenge view `ranking`/`goals`;
period `today`, `thisWeek`, `thisMonth`, `season`, `previousSeason`, `allTime`, `lastNDays`, `fixedWindow`; column
`time`, `speed` (speed or pace, by the facility's sport), `split`, `clockTime`, `dayBest` (the rider's best time of
the item today), `lapsToday` (the rider's laps today up to the result); both show a dash on results from before today; measure `laps`/`distance`; fit
`fit`/`fill`.

`DisplayDraftDTO` is the editable configuration and the body of create, preview and (inside `UpdateDisplayRequest`)
update:

| Field | Rule |
| --- | --- |
| `facilityId` | required; must exist in Facilities when the display is created or moved |
| `slug` | 1–64 characters, lowercase letters and digits in hyphen-separated groups (`^[a-z0-9]+(-[a-z0-9]+)*$`), unique |
| `name` | 1–100 characters, trimmed |
| `timeZone` | IANA id; Windows ids are refused. The admin UI starts a new screen in its facility's time zone (`Europe/Oslo` when unknown) and follows the facility when it changes, unless the zone was changed by hand |
| `seasonStartMonth`, `seasonEndMonth` | 1–12 (defaults 9 and 3) |
| `refreshSeconds` | 5–120 (default 10) |
| `header` | `enabled`, `leftAssetId?`, `title?` (≤100), `titleAssetId?`, `subtitle?` (≤200), `rightAssetId?`, `showClock`, `style` |
| `footer` | `enabled`, `text?` (≤200), `sponsorAssetIds` (≤6), `showUpdatedTime`, `showVeloTimeMark`, `style`, `showNotices` (the facility's notices, default `true`; rows saved before it existed read as `true`) |

`style` (header and footer) is `standard` (default: a dark header in both themes, a footer in the theme's surface
colour), `light` or `dark`; the last two fix the bar's background whatever the display `theme` is, e.g. a light header
so dark logos stay visible.
| `pages` | 0–20, shown in list order. Each: `layout`, `durationSeconds` 5–300, `title?` (≤100, replaces the header title), `panels`, `id?` |
| `pages[].panels` | 1 to the layout's slot count (single 1, twoColumns 2, threeColumns 3, grid2x2 4); `slot` is zero-based, unique and below the slot count; `kind`, `title?` (≤100), `settings`, `id?` |

Every referenced asset id must exist. On update, a page or panel `id` from the display's current version is kept;
other ids, and all ids on create and duplicate, are generated. Responses list panels by slot.

Panel settings (`DisplayPanelSettingsDTO`): fields that do not apply to the kind are cleared, and missing optional
fields get the defaults below. Normalising a normalised draft changes nothing.

| Kind | Settings |
| --- | --- |
| `latestResults` | `itemId` required; `rows` 5–40 (default 20); `columns` non-empty, distinct (default `time`, `speed`); `highlightSeconds` 1–3600 or null (0 means off); `threshold` optional; `excludeDernyPaced` optional; `hideBestOfDay` optional |
| `leaderboard` | `itemId` and `period` required; `rows` 3–25 (default 10); `columns` as above without `split`, `dayBest` and `lapsToday`; `threshold` optional; `excludeDernyPaced` optional |
| `lapTotals` | `period` required; `measure` (default `laps`); `rows` 3–48 (default 24); `columnCount` 1–3 (default 1) |
| `activity` | `period` required |
| `conditions` | none (only `hideTitle`) |
| `trackMap` | `riderValues` optional: distinct values of `speed`, `time` and `laps`, written under each rider's name in that order; empty is stored as null. `itemId` required with `time`, otherwise cleared |
| `challenge` | `challengeId` required; `challengeView` (default `ranking`); `challengeTeams` (true ranks the teams instead of the riders; false is stored as absent); `rows` 3–48 (default 10); `columnCount` 1–3 (default 1). The id is not checked when saving: a challenge can be cancelled later anyway, and the panel then says so |
| `text` | `text` 1–1000 characters (not trimmed; bold, italic and line breaks are rendered by the screen) |
| `image` | `assetId` required; `fit` (default `fit`) |

`hideTitle` applies to every kind: `true` leaves out the panel's title bar (title and period) on the screen; `false`
is stored as null.

`excludeDernyPaced`: `true` hides times ridden while a derny was on track (a leaderboard then ranks each rider's
best unpaced time); `false` and other kinds store null. It is passed to Statistics as `excludeDernyPaced=true`.

`hideBestOfDay` (latest results): `true` stops marking the day's best time; `false` and other kinds store null.

`threshold` (`DisplayThresholdDTO(direction, seconds)`) shows only results with a time `better` (strictly shorter)
or `worse` (strictly longer) than `seconds`, e.g. 200 m results better than 12 s. `seconds` is rounded to
milliseconds and must be above 0 and at most 86 400; null shows every result. Latest results filter entries before
the row limit; a leaderboard keeps riders whose best in the period is inside the threshold, ranked among themselves.
It is passed to Statistics as `durationBelow` / `durationAbove` (see
[statistics-public-contract.md](statistics-public-contract.md)).

Periods: `lastNDays` needs `days` 1–366; `fixedWindow` needs `fromUtc` (inclusive) before `toUtc` (exclusive),
converted to UTC; other kinds carry no fields. Periods resolve to UTC bounds at request time in the display's time
zone; see [Periods](#periods).

`DisplayAdministrationDTO(id, version, display, updatedAtUtc, updatedBy, lastSeenUtc?)`: `updatedBy` is the saving
user's `preferred_username`, else `name`, else `sub`. `DisplaySummaryDTO(id, facilityId, slug, name, isEnabled,
pageCount, version, updatedAtUtc, updatedBy, lastSeenUtc?)` is the list row. `lastSeenUtc` is when a screen last
fetched the display's content (see [Last seen](#last-seen)); null when never seen or unknown. `PublicDisplayDTO` carries the same configuration plus `id`,
`version` and `updatedAtUtc`, without `isEnabled` or author data.

`DisplayAdministrationDTO` and `DisplaySummaryDTO` also carry `screenKey?`, the facility's secret for screen links, and
the summary `isRestricted`.

## Screen access

One rule per facility (`displays.facility_screen_access`) says who may open its screens. Reading and saving it needs
`displays.manage` on the facility.

- `networks`: up to 20 public addresses or CIDR ranges, IPv4 or IPv6, stored normalised. Errors are keyed
  `networks[i]`: `invalid`, `private_address` (a private, link-local, carrier NAT or loopback address, which the
  gateway never passes on) and `too_wide` (wider than /8 for IPv4, /16 for IPv6); `networks`: `too_many`.
- `key`: made by the server, 10 characters without look-alikes. `useKey` keeps the current key or makes the first;
  `newKey` replaces it. Off removes it.
- Without networks and without a key everyone may open the screens. Otherwise a viewer needs an allowed address **or** the key.

The Displays API does not see viewers, so it does not enforce the rule: WebUI does, on every public screen route
([info screens guide](../docs/guides/info-screens.md)). That is why `slug/{slug}/access` is anonymous and holds the key's SHA-256 only, and
why the anonymous routes here must stay without a gateway route.

## Assets

Uploads are JSON: `data` is base64 (a `data:...;base64,` prefix from `FileReader.readAsDataURL` is accepted) of at
most 1 048 576 bytes (1 MB), which keeps the NSwag client and the WebUI BFF to a plain JSON body; the request body is
capped at 1.5 MB. The type is detected from content only: PNG, JPEG and WebP by magic bytes, SVG by parsing XML with
an `svg` root in the SVG namespace. A declared `contentType` that disagrees is refused (`image/jpg` counts as
`image/jpeg`). Width and height come from the PNG IHDR, the JPEG SOF segment, the WebP VP8/VP8L/VP8X header, or the
SVG `viewBox` (else `width`/`height` in px); 1–16384 each.

SVG is sanitized before storing, and `removed` lists what went (for the editor note):

- parsed with DTD processing ignored and no XML resolver: a DOCTYPE (common in editor exports) is dropped
  and never fetched; an entity reference is then undefined, so the file is refused as `malformed`, as is
  anything not well-formed;
- removed elements: `script`, `foreignObject`, `iframe`, `embed`, `object`, `frame`, `frameset`, `applet`,
  `handler`, `listener`, `link`, `meta`, `base`, `audio`, `video`, `canvas`, and every element outside the SVG
  namespace; `animate`, `animateMotion`, `animateTransform`, `animateColor`, `set` and `discard` when they target
  `href` or an `on*` attribute or carry a script URL;
- removed attributes: every `on*` attribute; `href`/`xlink:href` unless a `#fragment` or a
  `data:image/png|jpeg|webp` URL (so external `use`, `image` and `feImage` go); `xml:base`; any value with a
  `javascript:`, `vbscript:` or `data:text/html` URL (whitespace and control characters ignored);
- CSS in `<style>` and `style` (and any attribute with `url(`): `@import` rules are removed and `url()` with anything
  but a `#fragment` becomes `none`. CSS with backslash escapes, `image-set`, `src(`, `@font-face` or `expression(` is
  dropped whole;
- processing instructions (`xml-stylesheet`) and comments are removed.

Stored bytes are immutable per id (rename changes only the name). `GET /api/displays/assets/{id}` serves them with
`ETag: "<sha256>"`, `Cache-Control: public, max-age=31536000, immutable`, `X-Content-Type-Options: nosniff` and
`Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:` (the last two also on 404).
Screens and the editor show assets through `<img>`.

An asset is in use while any display references it (header, footer or an image panel). The `display_asset_use`
table records this on every save, and its restricting foreign key refuses the delete even under a concurrent save.

## Composed content

`DisplayContentDTO` is what the screen and the admin preview render. All times are UTC and all quantities SI:
durations are TimeSpan strings (`"00:00:11.4000000"`, `[d.]hh:mm:ss[.fffffff]`), distances metres, speeds metres per
second. The UI converts to km/h or pace and to local time, and localizes period names.

| DTO | Fields |
| --- | --- |
| `DisplayContentDTO` | `id`, `version` (preview: `00000000-…` and `0`), `slug`, `name`, `theme`, `language`, `refreshSeconds`, `timeZone`, `facility`, `header` (`DisplayHeaderDTO`), `footer` (`DisplayFooterDTO`, `sponsorAssetIds` always a list), `pages`, `generatedAtUtc`, `isPreview`, `isInactive` (Info screens off at the facility: no pages, no facility name; see [facility-subscription-contract.md](facility-subscription-contract.md#info-screens-phase-3)), `notices` (`DisplayNoticeDTO` list, below) |
| `DisplayNoticeDTO` | `id`, `severity` (`info`, `warning`, `error`), `title`, `body`: the facility's notices addressed to everyone that are active at composition time, in the display's language, most severe first. Read anonymously from Notifications (`GET /api/notifications/active?facilityId=`), cached per facility for the panel lifetime with a 12-hour last good list. Empty when `footer.showNotices` is off or nothing is known; null on an inactive screen. The frame shows at most 3 in the footer in place of its text, or in a footer bar of their own when the footer is off |
| `DisplayContentFacilityDTO` | `id`, `name` and `sport` (the facility's current Facilities `SportType` name; the screen's participant words follow it). `name` and `sport` are null when Facilities is unreachable or no longer knows it |
| `DisplayContentPageDTO` | `id`, `order` (zero-based rotation position), `title?` (replaces the header title), `durationSeconds`, `layout`, `panels` (by slot) |
| `DisplayContentPanelDTO` | `id`, `slot`, `kind`, `title?`, `settings` (the normalised `DisplayPanelSettingsDTO`, so `columns`, `rows`, `measure`, `columnCount`, `highlightSeconds` are available to the renderer), `status`, `reason?`, `period?`, `itemName?`, and one data field: `latestResults?`, `leaderboard?`, `lapTotals?`, `activity?`, `text?`, `image?`, `conditions?`, `trackMap?`, `challenge?` |
| `DisplayResolvedPeriodDTO` | `kind`, `fromUtc?` (inclusive), `toUtc?` (exclusive), `days?` (lastNDays), `seasonStartYear?`, `seasonEndYear?` (season and previousSeason) |
| `DisplayLatestResultsDTO` | `rows`: `DisplayLatestResultRowDTO(entryId, profileName, duration, speedMetresPerSecond, distanceMetres?, timeEndUtc, splitDurations, isNew, isBirthday, isBestOfDay, dernyPaced)` with `intermediates` (`DisplayIntermediateTimeDTO(distanceMetres?, elapsed)`), newest first |
| `DisplayLeaderboardDTO` | `rows`: `DisplayLeaderboardRowDTO(rank, entryId, profileName, duration, speedMetresPerSecond, timeEndUtc, isBirthday, dernyPaced)`, competition ranks (1, 1, 3) |
| `DisplayLapTotalsDTO` | `isAvailable`, `measure`, `rows`: `DisplayLapTotalsRowDTO(rank, profileName, lapCount, distanceMetres, isBirthday)` ranked by `measure` |
| `DisplayConditionsDTO` | `indoor`, `updatedAt`, `airDensity?`, `airDensityEstimated`, `airDensityMean?`, `pressure?`, `pressureSeaLevel?`, `temperature?`, `relativeHumidity?`, `outsideTemperature?`, `windSpeed?`, `windFromDirection?`, `credit?`, `creditUrl?`: the facility's `FacilityConditionsDTO` ([conditions-contract.md](conditions-contract.md)) in SI units; the MET values and the credit are `null` when only facility sensors are recent, and the screen shows the credit (CC BY 4.0) whenever it is set |
| `DisplayTrackMapDTO` | `tracks`: `DisplayTrackDTO(layoutId, closed, lapLengthMetres, outline, points)` with `outline` as `[longitude, latitude]` pairs in riding order and `points` as `DisplayTrackPointDTO(id, name, offsetMetres, timed)` measured along the lap. The riders are not in the content: the screen follows the facility live stream |
| `DisplayChallengeDTO` | `state` (`upcoming`, `running`, `settling`, `final`), `englishName`, `norwegianName`, `metric` (`laps`, `distance`, `activeDays`, `bestTime`), `itemName?`, `fromUtc`, `toUtc`, `goals`: `DisplayChallengeGoalDTO(target, reachedCount)` easiest first, `riderCount`, `rows`: `DisplayChallengeRowDTO(rank, profileName, score, goalLevel)`, competition ranks. Scores and targets are laps, metres, days or seconds, by the metric. `teamCount?` is set when the rows are teams, with the team's name in `profileName` |
| `DisplayActivityDTO` | `activeNow`, `sessions`, `riders`, `distanceMetres`, `activeWindow` (TimeSpan; "on track now" means a passing within it) |
| `DisplayTextDTO` | `text` (bold `**`, italic `*`, line breaks; rendered by the UI) |
| `DisplayImageDTO` | `assetId` (served by `GET /api/displays/assets/{id}`), `fit` |

Panel data by kind, all for the display's facility and only public riders, from the anonymous Statistics reads in
[statistics-public-contract.md](statistics-public-contract.md#facility-info-screen-reads):

- `latestResults`: `GET latest?itemId&limit=rows`. `isNew` is true when `timeEndUtc` is within `highlightSeconds`
  before `generatedAtUtc` (never when `highlightSeconds` is null); it is computed per request, not cached.
  `splitDurations` is empty for Simple items. `intermediates` are a Simple item's intermediate times (time from the
  start at each configured intermediate course point), empty for Multi items. The `split` column shows the Multi
  splits or the intermediate times; when every row's intermediates are at the same distances, the column header
  names those distances. Intermediate times always render before the `time` column, wherever `split` is configured.
  `isBestOfDay` comes from Statistics (the fastest public time of the item
  at the facility today in the display's time zone) and is cleared per request when `hideBestOfDay` is set.
  `riderDayBest` (init property) is the rider's best time of the item at the facility today in the display's time
  zone; `riderLapCount` is a running count of the rider's laps there today up to the result. Both are null on results
from before today. They are asked from Statistics (`riderDayBest`/`riderLapCount`) only when the
  panel shows the `dayBest`/`lapsToday` column, and are null otherwise; the screen shows a dash for a null value.
- Birthday and best-of-day flags (issue #406): every Statistics read passes `timeZone` = the display's zone, and
  `isBirthday` on latest, leaderboard and lap totals rows comes from Statistics' `IsBirthday`. The screen shows a cake
  after the rider's name, and a gold star after the name, a gold time and a gold row marker on the day's best time. Panel data is cached
  for at most 10 seconds, so the flags follow local midnight without a date in the cache key; a last good panel served
  during a Statistics outage keeps the flags it had.
- `dernyPaced` on latest and leaderboard rows is Statistics' `DernyPaced`: a time ridden while a derny was on track.
  The screen shows the derny symbol after the rider's name. With `excludeDernyPaced` no such row is left to mark.
- `leaderboard`: `GET leaderboard?itemId&from&to&limit=rows` over the resolved period.
- `lapTotals`: `GET lap-totals?from&to&limit=rows&measure`. No lap item for the facility's layout: `notConfigured`/`noDefaultLapItem`
  with `lapTotals.isAvailable = false` and no rows.
- `activity`: `GET /api/statistics/activity?from&to&facilityId`, which summarises at most 31 days. A resolved period
  longer than 31 days plus one hour (the DST hour of a calendar month), and allTime, is
  `notConfigured`/`periodTooLong` (season and previousSeason always are). The window ends at the earlier of the
  period end and now, and starts at most 31 days before that. A period that has not started is all zeros.
- `conditions`: `GET /api/conditions/facilities/{facilityId}/current` (anonymous). `404` (conditions off, no pin,
  nothing recent) and `402` (no Website subscription) are `notConfigured`/`noConditions`; other failures are
  `unavailable` like a Statistics failure. Halls show the estimated density, pressure, hall and outside temperature;
  outdoor tracks the weather's temperature and the wind.
- `trackMap`: the facility's layouts from Facilities that are in use and have an outline on the map
  ([facility-layout-outline-contract.md](facility-layout-outline-contract.md)). None is
  `notConfigured`/`noTrackOutline`; a Facilities failure is `unavailable`. The screen places the riders itself, from
  `GET /bff/facilities/{id}/live` ([track map plan](../docs/track-map-plan.md#live-track-map-on-an-info-screen)), and so
  are the `riderValues`. `itemName` names the item of the `time` value. An item that is not timed at the facility leaves
  it null, and the map still shows.
- `challenge`: `GET /api/challenges/screens/{facilityId}/{challengeId}?rows=&teams=` (anonymous, inside the cluster only;
  [challenges-contract.md](challenges-contract.md#info-screen-route)). `404` (gone, a draft, cancelled, or not counting the
  facility) is `notConfigured`/`challengeNotAvailable`; other failures are `unavailable`. The panel's title defaults to
  the challenge's name and its period is the challenge's. While it runs, `ranking` lists the riders (or the teams, with `challengeTeams`) and `goals` shows how
  many have reached each goal and each rider's (or team's, with the goals of the teams) way to the last one; without goals it is the ranking. From the end on, both
  show the winners above the rest, first marked as waiting for late rides and then as the final result.
- `text`, `image`: from the settings, always `ok`.
- `latestResults` and `leaderboard` also check the item against Statistics discovery (`GET public/discovery`): an item
  without a public configuration at the facility is `notConfigured`/`itemNotAtFacility`, and `itemName` is the
  item's name. When discovery fails the read runs anyway and `itemName` is null.

`status` is `ok` (the data field is set), `unavailable` (`reason: dependencyFailed`: Statistics failed, timed out
after 5 s or answered an error, and the panel has no last good data; other panels are unaffected) or `notConfigured` (see the reasons above; the editor
should flag the panel). The snapshot itself fails only when the display cannot be loaded.

Pages and panels of a preview without an `id` get placeholder ids `00000000-0000-0000-PPPP-SSSSSSSSSSSS`, with `PPPP`
the page index plus one and `SSSSSSSSSSSS` the slot plus one (zero for the page itself), all hexadecimal, so keys are
stable and unique within the draft. Ids the draft carries are kept.

WebUI renders it at `/display/{slug}` (reading the content and asset routes anonymously and passing ETags through),
one page per document without script at `/display/{slug}/basic` and `/display/{slug}/basic/{page}`, and with the same
`DisplayFrame` component in the admin preview; see [info screens guide](../docs/guides/info-screens.md).

### Periods

Resolved by `DisplayPeriodResolver` at request time in the display's IANA `timeZone`. Calendar boundaries are local
midnights converted to UTC; a midnight inside a DST gap moves to the first valid local time, an ambiguous midnight
takes the earlier instant.

| Kind | `[fromUtc, toUtc)` |
| --- | --- |
| `today` | today's local midnight to tomorrow's (23 or 25 hours on DST days) |
| `thisWeek` | Monday 00:00 of the ISO week to the next Monday |
| `thisMonth` | the 1st of the month to the 1st of the next |
| `season` | the 1st of `seasonStartMonth` to the 1st after `seasonEndMonth`, of the latest season that has started; when the start month is after the end month the season spans the year end (September 2026 to March 2027 is `seasonStartYear` 2026, `seasonEndYear` 2027). Between seasons it is the season that just ended |
| `previousSeason` | the season before `season` |
| `allTime` | no bounds |
| `lastNDays` | local midnight N-1 days ago to tomorrow's midnight (today and the N-1 days before; `days: 1` equals today) |
| `fixedWindow` | `fromUtc` to `toUtc` as saved (the admin editor's "Custom period": a start date and optional time, and an end date and optional exclusive end time, in the display's zone; no end time ends at the midnight after the end date) |

Bounds go to the Statistics latest, leaderboard and lap-totals reads as round-trip UTC strings (`"O"`, with
`+00:00`), URL-encoded by the generated client. The generated client sends the activity bounds as whole UTC seconds
without an offset (`"s"`), which the Statistics API reads in its host time zone: UTC in the deployed containers.

### ETag and caching

The content route sets `ETag` to a strong tag over the content's JSON with `generatedAtUtc` left out (SHA-256,
first 32 hex digits) and `Cache-Control: no-cache`. A matching `If-None-Match` (weak comparison, `*` matches) returns
304 with the same headers and no body. The tag changes when the configuration is saved (new version) or the data
changes, including `isNew` flags flipping and `itemName`/facility name lookups failing.

Composition uses the shared HybridCache (FusionCache with Redis, Module.Common `AddModuleCache`). Values are stored
as JSON strings. Keys and lifetimes:

| Key | Lifetime |
| --- | --- |
| `velotime:displays:panel:v1:{displayId}:{version}:{panelId}:{fromTicks or -}:{toTicks or -}` | `min(refreshSeconds, 10)` s, local and distributed |
| `velotime:displays:preview-panel:v1:{sha256(facilityId, kind, settings JSON, bounds)}` (drafts, never by id) | as above, with the draft's `refreshSeconds` |
| `velotime:displays:facility-name:v1:{facilityId}` | 60 s |
| `velotime:displays:facility-items:v1:{facilityId}` (discovery: item ids and names at the facility) | 60 s |
| `{panel or preview-panel key}:last-good` (the panel's last successful data) | 12 h |
| `velotime:displays:last-seen:v1:{displayId}` | 30 days |

Stampede protection shares one Statistics read per key across concurrent screens. A failed read (an `unavailable`
panel or a failed facility or discovery lookup) is not stored by the cache factory; it is set separately for 3 s, so
an outage is retried within a few seconds without every screen calling Statistics. Screens are public, so stale data
beats an unavailable panel: every successful panel read is also kept under its `:last-good` key, and a failed or
timed-out read serves that data (as `ok`) instead. The key carries the period bounds and display version, so a new
day, season or saved version never shows the previous one's data. If the cache itself fails the
panel is loaded directly. Nothing is invalidated on save: a save changes the version and so the panel keys, and the
other entries expire on their own. The display row itself is read from PostgreSQL on every content request.

### Last seen

Every content request for an enabled display (200 or 304) records the time in `velotime:displays:last-seen:v1:{id}`,
best effort: at most once per 5 s per display and API replica, with a 1 s timeout, failures logged and ignored, no
database write. The admin list, detail and update responses read it (`lastSeenUtc`); reads never create an entry. The
configuration route `GET /api/displays/slug/{slug}` and the preview do not record it.
