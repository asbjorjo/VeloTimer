# Display preferences

Signed-in users can choose **Profile → Units and time**. Distance (m/ft), speed
(km/h/mph/m/s), and time display are independent. Save persists one complete
snapshot to the account, without changing its language setting. Browser time
means the current device’s IANA zone, detected after interactivity; it is not a
saved fixed offset. Anonymous viewers use metres, km/h, and browser time.

Date/time formatting is independent of both numbers and the selected time zone.
By default, timestamps, calendar dates, and date/time pickers follow the resolved
UI language (also for anonymous viewers). **Date and time format** offers **Follow
UI language (default)**, **Browser format (current device)**, English, and Norwegian
Bokmål. The account snapshot persists `dateTimeCulture` as `null`, `browser`,
`en`, or `nb-NO` respectively. Missing/null values follow the UI language, not the
browser number culture. Selecting the default and saving clears an override;
discard restores the saved selection. Language changes reload the UI: the default
follows that language, while explicit overrides remain in effect. Numeric input
and output retain their existing formatting.

**Clock** picks a 12- or 24-hour clock independently of the UI language and the
date/time format: **Follow date and time format (default)**, **24-hour** or
**12-hour (AM/PM)**, persisted as `hourCycle` `null`, `h23` or `h12` in the same
snapshot. `ClockFormat.WithHourCycle` rewrites the short and long time patterns
of the effective date/time culture (dates untouched), so every "t", "T", "g" and
"G" format, the time pickers and the session and loop-health chart axes follow
it.

**Date format** likewise overrides only the numeric short date: **Follow date and
time format (default)**, `2026-11-30` (ISO 8601), `30.11.2026`, `30/11/2026` or
`11/30/2026`, persisted as `dateFormat` null, `yyyy-MM-dd`, `dd.MM.yyyy`,
`dd/MM/yyyy` or `MM/dd/yyyy`. `ClockFormat.WithDateFormat` sets the culture's short
date pattern (quoting `/`), so "d", "g", "G", date pickers and chart date labels
follow it; written dates with month names ("D") keep the culture's wording.
Signed out, the clock and date format follow the culture. Info screens (`/display/{slug}`)
are facility-wide and keep their own fixed 24-hour clock.

Named zones are searchable by IANA ID and catalogue label. Failed saves retain
the draft and keep the previous settings effective. Retry or discard explicitly.
Other unfinished editors keep a settings change pending until those edits are
finished/discarded. Pending settings are not applied or persisted. The layout
shows loading/error/retry rather than rendering server-local timestamps while
browser identity or signed-in preferences cannot be resolved.

Displayed timestamps include the zone and the applicable UTC offset. Ownership
editors retain precise original instants when untouched. A nonexistent local
time is rejected; repeated times require an explicit offset with its UTC instant.
Registration dates are inclusive in the selected zone; the end is the start of
the next calendar day, exclusive. DST days are not assumed to be 24 hours.
The same rules apply to midnight gaps/repeats and ownership column date filters.
Filters show their captured zone/boundaries and preserve the selected UTC interval
across later preference changes. Sorting and filtering remain server-side.

Distance editors preserve metres internally, enforce the original 0.001 m
minimum in the selected unit, and retain the exact SI value on untouched saves.
Numeric entry uses the browser number culture. Public speed bounds are entered
in the preferred unit but shared URLs remain invariant km/h. Untouched bounds
reuse their exact canonical values. Preference changes do not navigate, reset
paging, or change results. Durations/rolling observation windows are unchanged.
Samples, public results, and best-results API speeds are **km/h**, not m/s.

## Theme

The System/Light/Dark choice lives in the `velotime-theme` cookie, with the
resolved `velotime-dark` flag for the server's first paint (`wwwroot/theme.js`,
`ThemeState`). Signed out, that is all. Signed in, the account's saved
`themeMode` wins once display preferences load: `ThemeState.ApplySavedAsync`
rewrites both cookies, so later first paints use it with no flash. A theme picked
anywhere (top bar, side rail, Account) is saved to the account as well as the
cookie. An account that never picked a theme (null) keeps the browser's cookie
choice and is not overwritten by it, the same rule as language. A choice made in
the current session beats a saved value that loads later; a failed save keeps
the cookie choice.

## What's new (release notes)

**About → VeloTime** (`/about/velotime`) lists a hand-written "What's new" for
riders, coaches and facility admins. It is not the Versionize `CHANGELOG.md`,
which stays the developer record of commit subjects.

The source is [About/ReleaseNotes.json](About/ReleaseNotes.json), embedded in the
client assembly and read by `About/ReleaseNotes`. Each release is one day
(`date`, newest first) with a short `title` and a list of `items`. Every title and
item has `en` and `nb` text, and each item has an `audience`: `everyone`, `riders`,
`coaches` or `admins`. Everyone sees every item; items for a group get a label.

When a feature or fix that users will notice merges into `v2`, add an item to
today's release (or a new release at the top) in the same pull request. Write one
or two plain sentences that say what the user can do and where, in the app's own
words (Today, My riding, Account), and leave out internal names, issue numbers and
backend-only changes. `ReleaseNotesTests` checks both languages, the audiences and
the date order.

## Implemented integration behavior

`WebUI.Mud` registers scoped `DisplayPreferenceService` and
`DisplayPreferenceState` for server-interactive execution. The adapter uses the
existing delegated Profiles typed client, maps its generated DTOs to the shared
`Module.Profiles.Interface.Data` contracts, and passes cancellation and failures
through. `WebUI.Mud.Client` registers the same scoped state with the BFF-backed
`DisplayPreferenceHttpService` for WebAssembly.

`EffectiveDisplaySettings` keeps separate `NumberCulture` and `DateTimeCulture`.
The session state captures the resolved `CurrentUICulture` before asynchronous
initialization, and passes it explicitly when resolving loads and saved snapshots.
It never changes global/server cultures to implement a date/time override.
Editors and calendar filters keep their captured settings, timezone boundaries,
and UTC instants; only their presentation uses the date/time culture.

The preference BFF routes are in the cookie-authenticated `/api` group, return
`Cache-Control: no-store`, and validate antiforgery on mutations:

| Method and route | Semantics |
| --- | --- |
| GET `/api/profile/preferences/display` | Return complete `DisplayPreferenceDTO`; an account without saved settings receives m/km/h/browser, null zone ID and null date/time override without an insert. |
| PUT `/api/profile/preferences/display` | Accept complete `UpdateDisplayPreferenceRequest`, including nullable `dateTimeCulture`; return the successfully saved `DisplayPreferenceDTO` as 200 JSON. Browser/UTC mode clears the zone ID; named mode requires a supported IANA ID. |
| PUT `/api/profile/preferences/display/theme` | Accept `UpdateThemePreferenceRequest` (`themeMode` exactly `system`, `light` or `dark`); save only the theme and return the whole saved `DisplayPreferenceDTO`. |
| GET `/api/profile/preferences/time-zones` | Return the supported server catalogue as `TimeZoneOptionDTO` values (`id`, `displayName`). |

The BFF proxies the additive Profiles API routes
`GET/PUT /api/profiles/me/preferences/display`, `PUT /api/profiles/me/preferences/display/theme` and
`GET /api/profiles/me/preferences/time-zones`. Upstream validation and authorization
errors (including 400/422 and 401/403), conflicts, and availability failures remain
failures; a successful default is not substituted after an error. Backend
authorization remains authoritative.

Both `GET /api/transponders` and `GET /api/admin/timing/transponders` accept these
optional paired range parameters (the admin route also requires the Timing
administration policy):

- `lastSeenUtcStart`, `lastSeenUtcEnd` → `Filters.LastSeenUtcRange`
- `ownedFromUtcStart`, `ownedFromUtcEnd` → `Filters.OwnedFromUtcRange`
- `ownedToUtcStart`, `ownedToUtcEnd` → `Filters.OwnedToUtcRange`

The browser transport emits ISO 8601 round-trip UTC timestamps with seven
fractional-second digits. Start is inclusive and end exclusive. Both bounds are
required; offsets must be UTC (zero), start must precede end, and a range cannot
be combined with its legacy DateOnly filter. The BFF passes validated ranges
through the typed Timing client to SQL filtering before count and paging. The
legacy date-only query fields remain supported for existing callers.

`registrationDates.js` exports only `browserPresentation()`, returning
`{ timeZone, locale }`; calendar conversion and descriptions use the shared .NET
presenter. `RegistrationDates.test.mjs` has been updated to cover that export and
browser identity; calendar/DST presenter coverage is in
`DisplayPresentationTests`. This describes unit-test coverage, not browser E2E
verification.

## Verification scenarios for Tester

- Anonymous defaults and signed-in preferences in interactive server and WASM;
  loading, 401/403, offline/retry, saved success, retained failed draft/discard,
  missing/empty zone catalogue and searchable Europe/Oslo.
- Opposing UI/browser locales (English/nb-NO and Norwegian/en-US): default dates
  follow UI language, numbers remain unchanged. Save each explicit date/time
  override, reload, switch language, then clear the override and reload again.
  Verify picker labels, typed date/time input, 12/24-hour selection, date-column
  filters, captured filter captions, repeated-time choices, and discard/retry.
  Confirm null/omitted values and reject unsupported/empty/whitespace culture codes.
- m/ft and all three speeds; 36 km/h must display as 10 m/s. Decimal comma input,
  finite/nonnegative speed validation, SI threshold, and unchanged editor saves.
- Canonical speed URLs, repeated apply without drift, duration/cursor precision,
  preference-only changes without duplicate requests or paging changes.
- Oslo spring gap/autumn repeat (both offsets); original repeated-hour instant
  saved untouched with fractional ticks; changing wall input resets offset.
- Registration and date filters over 23/25-hour days, inclusive end/next-day
  exclusive boundary, midnight transitions (e.g. skipped Pacific/Apia day),
  explicit repeated-midnight choices and stable captured filter ranges.
- Existing status/ownership authorization, mobile table overflow, responsive form,
  keyboard zone search/offset choice, localized errors and cancellation/disposal.

No browser tools were available for visual or live interaction validation.
