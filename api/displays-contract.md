# Displays API contract

Phase 1 of [docs/info-screens-plan.md](../docs/info-screens-plan.md): storage, admin CRUD, assets and the saved
configuration. Composition with live data (the snapshot endpoint, caching, last seen) is phase 3. The OpenAPI
document is [VeloTime.Module.Displays.Api.json](VeloTime.Module.Displays.Api.json); the NSwag client is
`Module.Displays.Client` (`AddDisplaysClient()`, service `module-displays-api`). DTOs and enums live in
`Module.Displays.Interface`, and the generated client uses them directly.

## Routes

| Route | Auth | Result |
| --- | --- | --- |
| `GET /api/displays/slug/{slug}` | anonymous | `PublicDisplayDTO`: the saved configuration of an enabled display. Unknown, disabled or malformed slug: 404 |
| `GET /api/displays/assets/{id}` | anonymous | asset bytes; 304 on a matching `If-None-Match`; 404 when unknown |
| `GET /api/admin/displays?facilityId=` | `Displays.Admin` | `DisplaySummaryDTO[]` by name, optionally for one facility |
| `POST /api/admin/displays` | `Displays.Admin` | 201 `DisplayAdministrationDTO`; body `DisplayDraftDTO` |
| `GET /api/admin/displays/{id}` | `Displays.Admin` | `DisplayAdministrationDTO` with pages and panels |
| `PUT /api/admin/displays/{id}` | `Displays.Admin` | `DisplayAdministrationDTO`; body `UpdateDisplayRequest(expectedVersion, display)`. Replaces the whole display atomically; 409 on a stale version, 404 when the display was deleted meanwhile |
| `DELETE /api/admin/displays/{id}` | `Displays.Admin` | 204; pages, panels and asset uses cascade |
| `POST /api/admin/displays/{id}/duplicate` | `Displays.Admin` | 201 `DisplayAdministrationDTO`; body `DuplicateDisplayRequest(slug, name?)`; name defaults to "{name} (copy)"; the copy is always disabled |
| `POST /api/admin/displays/preview` | `Displays.Admin` | `DisplayDraftDTO`: the draft validated and normalised, not saved |
| `GET /api/admin/displays/assets` | `Displays.Admin` | `DisplayAssetDTO[]` by name (no bytes) |
| `POST /api/admin/displays/assets` | `Displays.Admin` | 201 `DisplayAssetUploadDTO(asset, sanitized, removed)`; body `UploadDisplayAssetRequest(name, data, contentType?)` |
| `PUT /api/admin/displays/assets/{id}` | `Displays.Admin` | `DisplayAssetDTO`; body `RenameDisplayAssetRequest(name)` |
| `DELETE /api/admin/displays/assets/{id}` | `Displays.Admin` | 204, or 409 `displays.asset_in_use` with a `displays` extension listing `DisplayReferenceDTO(id, slug, name)` |
| `GET /api/displays/references/facilities/{id}/dependencies` | `Administration.References` | `DependencySummary(count, description)`: displays bound to the facility, for the facility deletion check |

`Displays.Admin` is granted by the `displays.admin` permission (realm role `displays-admin`) or `velotime.admin`
(realm role `velotime-admin`). The `displays-admin` role also grants `administration.references.read`, which the
facility lookup on save and the WebUI facility pickers need. Policies live in Module.Common
`AdministrationAuthorization`.

## Errors

- Validation failures return a `ValidationProblem` with `code: displays.invalid`, keyed by camelCase JSON path (for
  example `pages[0].panels[1].settings.rows`, `footer.sponsorAssetIds[2]`). Codes come from `DisplayRules`:
  `required`, `too_long`, `invalid`, `out_of_range`, `not_allowed`, `duplicate`, `too_many`, `end_before_start`,
  `taken` (slug in use), `not_found` (asset or facility). Upload codes for `data`: `empty`, `invalid` (not base64),
  `too_large`, `unsupported_type`, `malformed`, `not_svg`, `no_size`, `invalid_size`; for `contentType`: `mismatch`.
- Other failures return ProblemDetails with a `code` extension: `displays.not_found` (404),
  `displays.version_conflict` (409), `displays.asset_in_use` (409), `displays.dependency_unavailable` (503, the
  Facilities lookup failed; nothing was saved).
- Unknown enum codes in a request body are a 400 from the JSON reader.

## Model

Enums travel as string codes: theme `light`/`dark`; language `en`/`nb-NO`; layout `single`, `twoColumns`,
`threeColumns`, `grid2x2`; panel kind `latestResults`, `leaderboard`, `lapTotals`, `activity`, `text`, `image`;
period `today`, `thisWeek`, `thisMonth`, `season`, `previousSeason`, `allTime`, `lastNDays`, `fixedWindow`; column
`time`, `speed` (speed or pace, by the facility's sport), `split`, `clockTime`; measure `laps`/`distance`; fit
`fit`/`fill`.

`DisplayDraftDTO` is the editable configuration and the body of create, preview and (inside `UpdateDisplayRequest`)
update:

| Field | Rule |
| --- | --- |
| `facilityId` | required; must exist in Facilities when the display is created or moved |
| `slug` | 1–64 characters, lowercase letters and digits in hyphen-separated groups (`^[a-z0-9]+(-[a-z0-9]+)*$`), unique |
| `name` | 1–100 characters, trimmed |
| `timeZone` | IANA id (default `Europe/Oslo`); Windows ids are refused |
| `seasonStartMonth`, `seasonEndMonth` | 1–12 (defaults 9 and 3) |
| `refreshSeconds` | 5–120 (default 10) |
| `header` | `enabled`, `leftAssetId?`, `title?` (≤100), `titleAssetId?`, `subtitle?` (≤200), `rightAssetId?`, `showClock` |
| `footer` | `enabled`, `text?` (≤200), `sponsorAssetIds` (≤6), `showUpdatedTime`, `showVeloTimeMark` |
| `pages` | 0–20, shown in list order. Each: `layout`, `durationSeconds` 5–300, `title?` (≤100, replaces the header title), `panels`, `id?` |
| `pages[].panels` | 1 to the layout's slot count (single 1, twoColumns 2, threeColumns 3, grid2x2 4); `slot` is zero-based, unique and below the slot count; `kind`, `title?` (≤100), `settings`, `id?` |

Every referenced asset id must exist. On update, a page or panel `id` from the display's current version is kept;
other ids, and all ids on create and duplicate, are generated. Responses list panels by slot.

Panel settings (`DisplayPanelSettingsDTO`): fields that do not apply to the kind are cleared, and missing optional
fields get the defaults below. Normalising a normalised draft changes nothing.

| Kind | Settings |
| --- | --- |
| `latestResults` | `itemId` required; `rows` 5–40 (default 20); `columns` non-empty, distinct (default `time`, `speed`); `highlightSeconds` 1–3600 or null (0 means off) |
| `leaderboard` | `itemId` and `period` required; `rows` 3–25 (default 10); `columns` as above without `split` |
| `lapTotals` | `period` required; `measure` (default `laps`); `rows` 3–48 (default 24); `columnCount` 1–3 (default 1) |
| `activity` | `period` required |
| `text` | `text` 1–1000 characters (not trimmed; bold, italic and line breaks are rendered in phase 3) |
| `image` | `assetId` required; `fit` (default `fit`) |

Periods: `lastNDays` needs `days` 1–366; `fixedWindow` needs `fromUtc` (inclusive) before `toUtc` (exclusive),
converted to UTC; other kinds carry no fields. Periods resolve to UTC bounds at request time in the display's time
zone (phase 3).

`DisplayAdministrationDTO(id, version, display, updatedAtUtc, updatedBy)`: `updatedBy` is the saving user's
`preferred_username`, else `name`, else `sub`. `PublicDisplayDTO` carries the same configuration plus `id`,
`version` and `updatedAtUtc`, without `isEnabled` or author data.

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
