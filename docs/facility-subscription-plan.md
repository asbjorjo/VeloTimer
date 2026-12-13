# Facility subscriptions (manual)

Status: approved plan; decisions confirmed by the owner on 2026-12-01. Phases 1, 2 and 3 implemented (see
[api/facility-subscription-contract.md](../api/facility-subscription-contract.md)). Surveyed `v2` at 2.1.0-alpha.119 on 2026-12-01.

## Summary

Platform admins switch two paid features on or off per facility, by hand, before any payment provider exists:

- **Website**: the facility's timing data is visible in VeloTime (statistics, sessions, live, Hall of fame, exports).
- **Info screens**: the facility's display screens (`/display/{slug}`) show content. This is an add-on to Website and
  is switched separately: a facility can have Website without Info screens, but Info screens require Website
  (confirmed by the owner on 2026-12-01).

When a feature is off, agents at the facility keep sending passings and Timing and Statistics keep processing them,
so nothing is lost. Only reads are blocked. Switching a feature back on shows everything, including what was
recorded while it was off.

The record is shaped so that Stripe facility plans can later write the same rows (`source = stripe`), and the
gating code stays the same. See the subscription estimate for the wider plan (RevenueCat for rider and coach plans,
Stripe for facility plans).

Three phases after this docs change: the subscription record and admin page, gating the website reads, then gating
info screens and polishing the WebUI.

## How facility data is visible today

Every read that exposes timing data at a facility already knows the facility, so a check per read is possible
without changing the statistics model.

| Surface | Module and route | Facility known from |
| --- | --- | --- |
| Public facility results (latest, leaderboard, lap totals) | Statistics `/public/facilities/{facilityId}/...`, `/public/lap-totals` | route, or each row's facility |
| Public discovery and results | Statistics `/public/discovery`, `/public/results` | configuration `FacilityId` |
| Today, best results, activity, Hall of fame | Statistics `/best-results`, `/activity`, `/hall-of-fame` | query `facilityId`, or row facility |
| Rider and coach sessions, entries, samples, trends | Statistics `/me/...`, `/riders/{riderId}/...` | `RidingSession.FacilityId`, `Sample.FacilityId`, `StatisticsEntry` facility |
| Live, coach live, squad live | Statistics `/me/live`, `/riders/{id}/live`, `/coach/live` | the live session's facility |
| FIT and TCX downloads | WebUI BFF over the session endpoints | the session's facility |
| Info screens | Displays `/display/{slug}` and its content route | `Display.FacilityId` (content reads Statistics public routes) |
| Admin timing views (installations, loop health, transponders seen) | Timing admin routes | installation facility assignment |

Statistics currently caches its facility course history from Facilities, and Access already shows the pattern
for a value that one module owns and others cache: the owner evicts a shared HybridCache key, and the backplane
reaches every replica.

## Design

### The record (Facilities owns it)

Facilities owns the subscription state, because it owns the facility. Two new tables in schema `facility`:

| Table | Columns | Notes |
| --- | --- | --- |
| `facility_subscription` | `facility_id`, `feature` (`website` / `displays`), `active`, `source` (`manual`), `valid_until` (nullable, UTC), `note`, `changed_by`, `changed_at`, `version` | one row per facility and feature; a missing row means off |
| `facility_subscription_change` | `id`, `facility_id`, `feature`, `active`, `valid_until`, `note`, `changed_by`, `changed_at` | append-only history for the admin page |

A feature is in effect when `active` is true and `valid_until` is empty or in the future. `valid_until` lets a
platform admin give a trial or a paid period that ends by itself, without a background job.

### Who can change it

A new platform-scoped permission `facility.subscription.manage`, held only by platform admins (no role grants it in
phase 1), with a policy `AccessPolicies.FacilitySubscriptions` (`AccessPolicyScope.Platform`). Facility admins can
read their facility's status but not change it.

### API (Facilities)

| Route | Who | Purpose |
| --- | --- | --- |
| `GET /api/facilities/subscriptions` | any caller, including service clients | the set of facilities and features in effect (the visibility snapshot) |
| `GET /api/facilities/facility/{id}/subscription` | facility admins of that facility, platform admins | status of both features, with history |
| `PUT /api/facilities/facility/{id}/subscription/{feature}` | `FacilitySubscriptions` | set `active`, `valid_until`, `note`; optimistic `version` |

The visibility snapshot is small (facility ids and features) and is cached by readers under one shared key,
`velotime:facilities:subscriptions:v1`, that Facilities evicts after every change. Readers also refresh it at least
every 60 seconds so a missed eviction or a `valid_until` passing heals on its own.

### Checking it

A shared `IFacilityVisibility` in `Module.Facilities.Client` (`IsVisible(facilityId, feature)`,
`VisibleFacilities(feature)`) reads the cached snapshot. Checks run in the API that owns the data, never only in the
WebUI:

- **Statistics** filters every read in the table above by `website`: a read of one hidden facility, or of a session
  there, answers `402 Payment Required` with problem code `facility.subscription_inactive` (owner decision
  2026-12-01: not `404`, which reads as "does not exist"), lists across facilities drop rows from hidden facilities
  (in SQL, with the visible facility ids), and live streams skip sessions at hidden facilities.
- **Displays** answers the content route with an "inactive" state when `displays` or `website` is off at the
  screen's facility. The WebUI screen answers `402` with a neutral VeloTime page with no data and keeps checking
  back, so a TV comes back by itself when the feature is switched on; a running screen's frame request gets a `402`
  problem (`facility.subscription_inactive`) and reloads onto that page.
- **Platform admins** see everything, with an "Inactive" badge, so they can check a facility before switching it on.

Timing ingestion, Statistics processing and recomputes do not check visibility.

### WebUI

- Admin Facilities page: a Subscription section per facility with two switches (Website, Info screens), an optional
  end date and note, and the change history. Only platform admins can change it.
- Facility pickers (Today, Hall of fame, public statistics, sessions) list only visible facilities for everyone
  except platform admins. The info screen editor keeps every facility the admin manages (decision 4).
- Facility admins see a banner on their admin pages when a feature is off, saying riders cannot see the data yet.
- A What's new item is not needed for phase 1 (admin-only), but the first rider-visible change gets one.

## Phases

| Phase | Scope | Effort |
| --- | --- | --- |
| 1. Subscription record | Facilities model, migration (existing facilities get both features on), history, the three routes, `facility.subscription.manage` and policy, shared cache key and eviction, `IFacilityVisibility`, admin page section, permission matrix and endpoint tests | 2 to 3 days |
| 2. Gate the website | Statistics checks on every read in the table, SQL filters on lists, live stream filter, FIT/TCX via the session check, facility pickers, admin banner, tests per route for on, off and expired | 3 to 4 days |
| 3. Gate info screens | Displays public routes return the inactive state, inactive screen page, editor banner, tests | 1 to 2 days |

Each phase is one PR on `v2`. Deploy order per phase: Facilities migration, then Facilities API, then the readers.

## Decisions (confirmed 2026-12-01)

1. ~~**Info screens without Website?**~~ Decided 2026-12-01: not possible. Turning Website off hides the screens too,
   and the Info screens switch is disabled while Website is off. Also decided: turning Website off leaves
   the Info screens row as it is, so switching Website back on restores both.
2. **Existing facilities after the migration?** Decided: both features on, so nothing disappears at deploy.
3. **New facilities?** Decided: both off until a platform admin switches them on.
4. **What do facility admins see when Website is off?** Decided: all admin pages (facility, layouts, timing, loop
   health, transponders seen, display editor and preview) keep working, so they can set up before going live;
   rider-facing data stays hidden from them too.
5. **Riders' own sessions at a hidden facility?** Decided: hidden as well, matching "nothing is visible", and back
   when the facility is switched on.
6. **Data recorded while off?** Decided: becomes visible on reactivation (no recompute, nothing stored twice).
   Hiding only that period would need a visibility window per facility and is not worth it now.
7. **End dates?** Decided: keep the optional `valid_until` from the start; it is cheap and covers trials.
8. **Rider transponder registration and profile?** Decided: not gated; they are not tied to a facility.

## Later

- Stripe facility plans write `facility_subscription` with `source = stripe` and `valid_until` = the paid period end.
- Rider and coach plans (RevenueCat) are user-scoped and live in Access snapshots, not here.
