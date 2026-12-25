# Facility subscription contract

Manual facility subscriptions, phase 1 of [docs/facility-subscription-plan.md](../docs/facility-subscription-plan.md).
Facilities owns the record; every reader of facility data caches the visibility snapshot.

## Features

| Feature | Meaning | Rule |
| --- | --- | --- |
| `website` | The facility's timing data is visible in VeloTime. | none |
| `displays` | The facility's info screens show content. | In effect only while `website` is; can only be switched on while `website` is in effect. |

A feature is in effect when it is active and `validUntilUtc` is empty or in the future. A facility with no row for a
feature has it off. Existing facilities were migrated with both features on; new facilities start with both off.
Switching `website` off keeps the `displays` row as it is, so switching `website` on again restores both.

## Routes (Facilities API)

| Route | Authorization | Response |
| --- | --- | --- |
| `GET /api/facilities/subscriptions` | anonymous | `FacilityVisibilitySnapshot`: facilities with `website` in effect, with `displays` and both end dates |
| `GET /api/facilities/facility?feature={feature}` | anonymous | `FacilityDTO[]` ordered by name: only the facilities with `feature` in effect (`displays` needs `website` too); 400 `unknown_feature` for any other value. Without `feature` it lists every facility, which services that resolve names rely on. Apps list `?feature=website` ([app developer guide](../docs/app-developer-guide.md#tracks-and-timing-points)) |
| `GET /api/facilities/facility/{id}/subscription` | `Facilities.Admin` plus `facility.manage` on the facility | `FacilitySubscriptionDTO`: both features (`active`, `inEffect`, `validUntilUtc`, `note`, `changedBy`, `changedAtUtc`, `version`) and the last 100 changes, newest first; 404 for an unknown facility |
| `PUT /api/facilities/facility/{id}/subscription/{feature}` | `Facilities.Subscriptions.Admin` (`facility.subscription.manage` on the platform, platform admins only) | body `SetFacilitySubscriptionRequest(active, validUntilUtc?, note?, version)`; 200 with the updated `FacilitySubscriptionDTO` |

`PUT` refusals carry a stable `code` in the problem details:

| Status | `code` | When |
| --- | --- | --- |
| 400 | `unknown_feature` | feature is not `website` or `displays` |
| 400 | `valid_until_in_past` | switching on with an end date that has passed |
| 400 | `note_too_long` | note over 500 characters |
| 404 | | unknown facility |
| 409 | `website_required` | switching `displays` on while `website` is not in effect |
| 409 | `version_conflict` | `version` is not the stored one (0 for a feature never set) |

The WebUI BFF proxies these as `GET /api/admin/facilities/visibility`, `GET /api/admin/facilities/{id}/subscription`
and `PUT /api/admin/facilities/{id}/subscription/{feature}` with the same policies.

## Caching

Readers use `IFacilityVisibility` (`services.AddFacilitiesClient(); services.AddFacilityVisibility();`), which caches the
snapshot in HybridCache under `velotime:facilities:subscriptions:v1` for at most 60 seconds. Facilities removes that key
after every change, and the backplane reaches every replica. End dates travel in the snapshot and are checked against
the clock on every read, so a cached copy never shows a feature past its end. A failed read is not cached.

While Facilities cannot be reached, a reader keeps using the last snapshot it read; a process that never read one
fails closed (Statistics then hides every facility except from platform admins). Ingestion and statistics processing
never check the snapshot.

## Statistics reads (phase 2)

Statistics shows a facility's data only while Website is in effect there. Platform admins (Access snapshot
`PlatformAdministrator`) see everything. A read of one facility, or of one session, at a hidden facility answers
`402 Payment Required` with a problem body whose `code` is `facility.subscription_inactive` (owner decision
2026-12-01: never `404`, which would read as "does not exist"). Reads across facilities keep their `200` and leave
the hidden facilities' rows out:

| Route | Facility hidden |
| --- | --- |
| `GET /public/facilities/{id}/latest`, `/leaderboard`, `/lap-totals` | `402` |
| `GET /public/lap-totals`, `/hall-of-fame` | rows from hidden facilities are left out; with `facilityId` of a hidden facility, `402` |
| `GET /public/discovery` | configurations at hidden facilities are left out |
| `GET /public/results` | `402` for a selection at a hidden facility (a bad selection is still `400`) |
| `GET /best-results`, `/activity` | rows and sessions from hidden facilities are left out; with `facilityId` of a hidden facility, `402` |
| `GET /me/sessions`, `/riders/{id}/riding-sessions`, session-best trends | sessions at hidden facilities are left out; with `facilityId` of a hidden facility, `402` |
| `GET /me/sessions/{id}` and its `/entries`, `/samples` (and the rider routes) | `402` for a session at a hidden facility; an unknown session is still `404` |
| `GET /me/live/session`, `/riders/{id}/live/session` | `402` while the live session is at a hidden facility |
| `GET /me/live`, `/riders/{id}/live`, `/coach/live` (streams) | visibility is read again on every refresh; a session at a hidden facility reads as ended |

The visibility snapshot lists only facilities with Website in effect, so a `facilityId` Statistics cannot find there
(an unknown facility too) answers `402` to everyone but platform admins.

Cached all-time boards and totals carry a fingerprint of the visible set in their cache key, so a cached answer never
crosses a subscription change. FIT and TCX downloads go through the session reads, so they follow the same rule.

The WebUI BFF lists the facilities rider-facing pickers show at `GET /api/facilities/visible` (anonymous; Website in
effect, or all of them for platform admins with `websiteOff: true` on those without it, which the pickers label
"Disabled"; all of them if the snapshot cannot be read, since Statistics enforces the rule on the data).
The public facility map, `GET /api/facilities/map` (docs/track-map-plan.md, phase 3), lists the same facilities.
Facility admin pages keep listing every facility they manage, and the facility page shows a banner while Website is off.

## Opening date

A facility can have an optional opening date (`FacilityDTO.OpeningDate`, `SaveFacilityRequest.OpeningDate`: a local
date at the facility; null or left out means always open, so an update without it clears it). Training and test days
before it count for the rider but are not official. The snapshot carries `OfficialFromUtc` for every facility with an
opening date, listed even without Website: local midnight of the date in the facility's time zone, rounded up to a
whole UTC hour so the hourly statistics rollups split exactly at it (only half-hour offset zones move). Changing the
date or the time zone evicts the snapshot.

`TimeZone` is each listed facility's IANA time zone. Statistics counts whole days in it for
[signed-out callers](statistics-public-contract.md#signed-out-callers). Null comes from a Facilities release before it was
sent and counts as the default zone (`Europe/Oslo`).

Statistics applies it at query time (no recompute, so a change shows on the next read): every anonymous read
(`/public/*`, `/hall-of-fame`, `/best-results`, `/activity`, and through them Today, Results and info screens) leaves out
entries and riding sessions that end before the official start, for every caller including platform admins (owner
decision 2026-12-11). The rider's own reads (`/me/*`), coach reads (`/riders/{id}/*`), live rider streams and admin reads keep
them; the public facility live stream leaves them out. All-time lap totals subtract the rollup hours before the opening from the running totals. Cached boards carry a
fingerprint of the official starts in their key. `FacilityOpeningDateTests` calls every anonymous route and fails when
a new one is added without joining it.

## Info screens (phase 3)

Displays shows a screen's content only while Info screens (and so Website) is in effect at its facility:

| Route | Info screens off |
| --- | --- |
| `GET /api/displays/slug/{slug}/content` | `200` with `isInactive: true`: the display's settings (theme, language, refresh, zone, header, footer), no pages and no facility name, so the screen learns nothing about the facility's data. Statistics and Facilities are not read. `503 displays.dependency_unavailable` while the snapshot cannot be read |
| `POST /api/admin/displays/preview` | composed as usual, with `isInactive: true` so the editor shows a banner; an unreadable snapshot does not block it |
| WebUI `GET /display/{slug}` (and `/basic`) | `402` HTML page "Screen not active" with the `X-VeloTime-Display` marker and a meta refresh every `max(60, refreshSeconds)` seconds, so a TV comes back by itself |
| WebUI `GET /bff/displays/{slug}/frame` | `402` problem with code `facility.subscription_inactive`; `display.js` then reloads onto the screen page above |

The Displays API keeps `200` for the content route because the WebUI needs the screen's settings to render the
inactive page; the public answers are `402`, never `404` (owner decision 2026-12-01).
