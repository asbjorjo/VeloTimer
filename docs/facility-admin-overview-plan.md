# Facility admin overview

Owner request (2026-12-09): a landing page for facility admins that shows the facility's current sport, a good chart
of recent activity over time, agent and loop status, and the other things a facility admin needs, and that takes
clutter out of the admin menu by moving entries onto the page as cards and links.

Status: plan only, owner questions at the end. Mockups (invented data) are in the project files under
`facility-admin-overview/`: desktop light and dark, and phone.

## Summary

- A new page, **Admin → Overview** at `/admin`, becomes the admin area's home for everyone with a facility grant.
  It is about one facility at a time: facility admins see only their facilities, platform admins pick any facility.
- The page has a header (facility, sport, time zone, live timing and subscription chips, facility picker), four
  status tiles, an activity chart, an agents-and-loops card, a "Needs attention" list, a "When the track is busy"
  heatmap, and small link cards for facility settings, info screens, notices, riders and results, and people.
- Two new read endpoints carry the data that does not exist today: a facility activity series in Statistics, and a
  facility filter plus agent fields on the Timing loop health overview. A BFF endpoint composes the header and the
  attention list.
- The admin rail shrinks from up to 15 links in 7 groups to Overview, three facility links and a Platform group.
  Pages that move off the rail stay reachable from the Overview cards.

## What exists today

### Admin rail

The rail (`WebUI.Mud.Client/Layout/NavMenu.razor`) lists every page the user's grants open, in six groups. A
facility admin (role `facility-admin`) sees eight links in six groups: Installations, Loop health, Transponders seen,
Facilities, Results moderation, Info screens, Notices and Access. A platform admin sees fifteen. The Admin area
button opens the first permitted page (`MainLayout.razor`, `_adminHome`), so a facility admin lands on the
installation list, which says nothing about how the facility is doing.

Every facility page has its own facility picker (Transponders seen, Loop health, Info screens, Notices, Access), and
none of them share a choice: switching facility on one page does not carry to the next.

### Data that already exists

| Card | Source today | Notes |
| --- | --- | --- |
| Facility, time zone, live timing, layouts | Facilities `GET /facility/{id}`, BFF `/admin/lookups/facilities` | `FacilityDTO.CurrentSport` is set since multi-sport phase 2 |
| Sport and its history | BFF `GET /admin/facilities/{id}/sports` | Change sport stays on the facility details page (`FacilitySportSection`) |
| Subscription | BFF `GET /admin/facilities/{id}/subscription` | Platform-only to change; read is fine for the facility |
| Installations, agent state | BFF `/admin/timing/installations` (`InstallationDTO`: `AgentStatus`, `LastSeen`, `AgentTokenFetchedAtUtc`, `Capabilities`) | `LastSeen` moves on passings and loop status, at `LastSeenResolution` steps |
| Loops now | BFF `/admin/timing/loop-health` (`LoopHealthOverview`) | Lists every permitted installation; no facility filter, no agent status or version |
| Activity | BFF `/api/statistics/activity` (`ActivitySummaryDTO`) | One total, public profiles only, 31 days max; no series |
| Transponders seen, derny list | BFF `/admin/timing/facilities/{id}/transponders-seen`, `/admin/facilities/{id}/derny-transponders` | |
| Info screens | BFF admin displays list (`DisplayDTO.FacilityId`) | |
| Notices | BFF `/api/admin/notifications` | Facility-scoped notices since #336 |
| People | BFF `/api/access/grants`, `/api/access/invites` | |
| Recompute backlog | BFF `/admin/statistics/recompute` | Platform `statistics.definitions.manage` only |

`statistics.riding_session` has `ix_riding_session_facility_time (facility_id, time_end)`, sessions carry
`stats_profile_user_id` (null for unowned transponders), `distance_metres`, `moving_time` and `sport_type`. That is
enough for an activity series without a new table.

## The page

Route `/admin`, title "Overview". Layout on a 12-column grid (mockup `desktop-light.png`); on phones every card is
full width in the order below (`phone-light.png`).

### Header

- Facility name (h1), with the facility picker on the right. The picker lists the facilities the user holds any
  facility permission on (`FacilityAccess.Facilities(...)` over all facility permissions); platform admins get every
  facility. With one facility the picker is hidden.
- Chips: **current sport** (filled, with "since" date from the sport history), time zone, Live timing on/off,
  subscription features (Website, Info screens). The sport chip links to Change sport for users with
  `facility.manage`.
- The chosen facility is in the URL (`/admin?facility={id}`) so links can be shared, and is remembered for the next
  visit (see question 3).

### Status tiles (StatTile)

1. **On track now**: riders whose session ended within the active window (2 min), and time since the last passing.
2. **Riders today**: distinct riders today in the facility's time zone, with the change against the same weekday last
   week.
3. **Distance today**: km (the km rule from #274), with sessions and ride time as the caption. Sports without laps
   use the same tile; it is distance and time, not laps.
4. **Timing**: "All OK" in green, or the number of issues in warning/error tone, with "N agents online · M of K
   loops OK".

### Activity chart

A bar chart of **riders per bucket** (track blue), a line for **distance** on the right axis (sprinter red), and a
dashed line for the **previous period** of riders (muted), so busy and quiet weeks read at a glance. Range switch:
24 h (hourly), 7 days (daily), 30 days (daily, default), 12 months (weekly). Buckets are in the facility's time zone.
Hover shows riders, sessions, distance and ride time for the bucket.

MudBlazor 9.5's `MudChart` has bar and line types but no mixed bar-and-line chart with two axes. Phase 2 adds a
`ComboChart` to `Components/Ui` as a small SVG component (bars, one line on a second axis, one ghost line), themed
from the tokens like `TrendChart`. If the owner prefers to stay on `MudChart`, the fallback is a bar chart with a
metric switch (Riders, Sessions, Distance, Ride time) and no second axis.

Counting: every session at the facility counts, **private profiles and unowned transponders included**, as numbers
only. Riders are distinct stats profiles plus distinct unowned transponders. This differs from the public Today
tiles (public profiles only) on purpose: the facility admin needs the real load on the track (question 2).

### When the track is busy

A weekday × hour heatmap of average riders on track over the last 8 weeks, 06–23 local time (MudBlazor `HeatMap`
chart type, track-blue ramp). Useful for opening hours, staffing and when to schedule maintenance. Phase 2.

### Agents and loops

One block per installation assigned to the facility now:

- Agent: description, agent id, agent version (from the capability report), status chip, "seen N ago", clock
  synchronised (from loop status `TimeSynchronised`).
- Loops: name and loop id, passings in the last hour, and a status chip: OK, Noisy, Clock not synced, Many weak
  reads, No passings (when the facility had riders in the last hour but this loop saw none), No status.
- "Loop health →" opens the existing installation loop health page.

Agent status is derived, not stored:

| Status | Rule |
| --- | --- |
| Online | `LastSeen` (passing or loop status) within 5 min |
| Idle | `LastSeen` older, but the agent fetched a token within the token lifetime: the agent runs, the decoder is quiet |
| Offline | neither of the above; error tone |
| Pending / Revoked | from `AgentStatus`; Pending links to the enrollment code |

Thresholds are options in Timing (`Timing:Overview:OnlineWindow`, default 5 min), not hard-coded (question 4).

### Needs attention

A short list, worst first, each line with a link to the page that fixes it. Empty shows "Nothing needs attention".
Rules for phase 3:

- Agent offline or idle while riders were on track in the last hour.
- Loop noisy, clock not synchronised, weak-read share above the loop health page's warning level, or no passings
  while others had them.
- Transponders flagged with low battery in their last session at this facility (the battery warning rule, #335).
- Enrollment code issued but not used, or expiring within a day.
- Info screens exist but the Info screens subscription is off (screens show the subscription notice).
- A recompute for this facility is queued or running (shown to everyone who sees the page, as information).

### Link cards

| Card | Content | Needs |
| --- | --- | --- |
| Facility | Active layout, time zone, derny transponders, subscription; Edit, Course layouts, Change sport | `facility.manage` |
| Info screens | The facility's screens (name, pages), All → | `displays.manage` |
| Notices | Active facility notices, New → | `notifications.manage` |
| Riders and results | Transponders seen (count, 7 days), Moderate results | `transponders.view`, `entries.moderate` |
| People | Facility admins and other grants (count), pending invites | `access.manage` |

Cards hide when the user lacks their permission. A `facility-display-admin` sees only the header and Info screens;
a `facility-timing-viewer` sees the header, tiles, chart, Agents and loops, attention and Riders and results.

## Access

- The page opens for any facility permission on any facility (a new shared policy `Facility.Overview`,
  `AccessPolicyScope.Anywhere` over the facility permissions). Coaches (rider grants only) do not get it.
- Every read is checked per facility on the server, as today. The activity series needs `timing.view` or
  `facility.manage` on the facility (both in `facility-admin` and `facility-timing-viewer`).
- Platform admins see every facility and every card. Users with only a platform grant that is not facility-shaped
  (`statistics-definitions-admin`) keep landing on their first page.

## New endpoints

All times UTC, distances in metres, durations as ISO 8601 / `TimeSpan`, per the repository conventions. Each comes
with its `api/*-contract.md` and regenerated OpenAPI document.

### Statistics: facility activity series (phase 2)

`GET /admin/facilities/{facilityId}/activity?from&to&bucket=hour|day|week`

```text
FacilityActivitySeriesDTO(
  Guid FacilityId, DateTimeOffset From, DateTimeOffset To, string Bucket, string TimeZone,
  IReadOnlyList<FacilityActivityBucketDTO> Buckets,     // Start (UTC instant of the local bucket start), Riders, Sessions, DistanceMetres, RideTime
  IReadOnlyList<FacilityActivityBucketDTO> Previous,    // the same length range before From
  int ActiveNow, DateTimeOffset? LastPassingAt, TimeSpan ActiveWindow, DateTimeOffset AsOfUtc)
```

- One SQL pass over `riding_session` on `ix_riding_session_facility_time`, grouped by
  `date_trunc(bucket, time_start AT TIME ZONE tz)`; riders = distinct `coalesce(stats_profile_user_id, transponder_id)`.
- Limits: hour ≤ 7 days, day ≤ 92 days, week ≤ 400 days. 60 s HybridCache per (facility, range, bucket); ranges
  ending now reuse the 15 s live window like the public activity endpoint.
- Sessions count in the bucket they start in; a session over midnight counts on its first day.
- Verified on PostgreSQL 18 with the plan (`EXPLAIN`) in the PR; SQLite test hosts get the in-memory fallback.

`GET /admin/facilities/{facilityId}/activity/heatmap?weeks=8` returns 7 × 24 averages of riders on track (sessions
overlapping each local hour, averaged over the weeks). Same access and cache.

### Timing: facility filter and agent fields on the loop health overview (phase 1)

Additive change to `GET /admin/loop-health`:

- `?facilityId=` narrows to installations assigned to that facility now (checked against the caller's grants).
- `LoopHealthInstallation` gains `FacilityId`, `AgentStatus`, `AgentVersion`, `AgentTokenFetchedAt`,
  `EnrollmentCodeExpiresAt`, and a derived `Health` (`Online`, `Idle`, `Offline`, `Pending`, `Revoked`).
- `LoopHealthCurrent` gains a derived `State` (`Ok`, `Noisy`, `NotSynchronised`, `WeakReads`, `NoPassings`,
  `NoStatus`) so the WebUI does not duplicate the loop health page's rules; the loop health page switches to it too.

### BFF: overview (phases 1 and 3)

`GET /api/admin/facilities/{facilityId}/overview` composes the header and the counts: facility, current sport and
since date, subscription, live timing, active layout, counts of info screens, active notices, derny transponders,
transponders seen (7 days), grants and pending invites, and (phase 3) the attention list. Each section is loaded in
parallel with its own timeout and comes back `null` with an error flag when its module is slow, so one module never
blanks the page. The activity chart and Agents and loops load on their own, because they refresh on their own
(every 30 s while the page is visible).

No new messages, topology rules or migrations.

## Menu changes

Proposed rail (mockup):

```text
Overview
This facility
  Timing          → installations list (installation tabs already hold loop health and replays)
  Info screens
  Notices
Platform          (platform grants only)
  Facilities      → facility list, create and delete
  Transponders    → registry and ownership
  Statistics      → one page with tabs: Items, Configurations, Recompute, Storage
  Access
```

- **Off the rail, on the Overview**: Loop health (Agents and loops card), Transponders seen and Results moderation
  (Riders and results card), Access for facility admins (People card), Facilities for facility admins (Facility
  card and header Edit). Their routes stay, so bookmarks keep working.
- **Statistics** for platform admins becomes one rail link to a tabbed page; the four routes stay and select the tab.
- A facility admin's rail goes from 8 links in 6 groups to 4 links in 1 group; a platform admin's from 15 to 8.
- The Admin area button opens `/admin` for everyone who can see it.
- **Shared facility choice**: the Overview's facility becomes the default on every facility page (Transponders seen,
  Info screens, Notices, Loop health, Access), and those pages get a "← Overview" back link. Their own pickers stay
  for switching in place and update the shared choice.
- On phones the drawer carries the same rail, so the shorter menu helps there most.

## Phases

1. **Page shell and timing** (WebUI, Timing): `/admin` with header, facility picker and shared facility choice,
   Agents and loops card (Timing overview filter and agent fields), Timing tile, link cards from existing endpoints,
   BFF overview without the attention list, new rail and Admin home. Localized strings in both resx files and a
   "What's new" item.
2. **Activity** (Statistics, WebUI): activity series and heatmap endpoints with contract, `ComboChart`, the three
   activity tiles, the busy heatmap.
3. **Needs attention** (BFF, Timing): the rules above in the BFF overview, shared with the Timing tile.
4. **Tidy the rest** (WebUI): Statistics tabbed page, "← Overview" back links, remove the per-page pickers' own
   memory in favour of the shared choice.

Each phase is one PR into develop with screenshots (desktop light and dark, phone in Norwegian).

## Questions for the owner

1. **Rail for facility admins**: keep Overview plus Timing, Info screens and Notices on the rail (recommended), or
   Overview only with everything else as cards?
2. **Activity counts**: count private profiles and unowned transponders as numbers on the admin chart (recommended),
   or match the public Today tiles (public profiles only)?
3. **Remembering the facility**: remember the last facility in a cookie (`velotime-admin-facility`, added to the
   cookie register), or start from the user's home facility when they administer it, else the first one
   (recommended: home facility first, then the cookie)?
4. **Agent online window**: Online when seen within 5 minutes, Idle when only the token fetch is recent
   (recommended), or another window?
5. **Chart**: bars for riders with a distance line on a second axis (new small SVG `ComboChart`, recommended), or
   stay on `MudChart` with a metric switch?
6. **Busy heatmap**: include it in phase 2 (recommended), or leave it out?
