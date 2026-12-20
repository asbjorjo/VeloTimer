# Facility admin overview

Owner request (2026-12-09): a landing page for facility admins that shows the facility's current sport, a good chart
of recent activity over time, agent and loop status, and the other things a facility admin needs, and that takes
clutter out of the admin menu by moving entries onto the page as cards and links.

Status: plan only; owner decisions confirmed 2026-12-09 (see Decisions). Mockups (invented data) are in the project files under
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
- The chosen facility is in the URL (`/admin?facility={id}`) so links can be shared. The last choice is saved on the
  account in Profiles (`profiles.admin_facility_preference`, like the home facility preference), so it follows the
  user to every device; no cookie. With nothing saved, the page starts on the user's home facility when they
  administer it, otherwise the first facility they administer.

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
24 h (hourly), 7 days (daily), 28 days (daily, default; whole weeks so every weekday counts four times), 12 months (weekly), and Custom: any whole local days up to
366 (hourly for one day, daily up to 92 days, whole Monday weeks beyond, which the heatmap then covers too), compared with as many days before. Buckets are in the
facility's time zone.
Hover shows riders, sessions, distance and ride time for the bucket.

MudBlazor 9.5's `MudChart` draws one chart type with one y-axis, so it cannot combine bars with a line on a second
axis. Phase 2 adds a `ComboChart` to `Components/Ui`: a Razor component that draws the SVG itself (axes, bars, one
line on a second axis, a dashed previous-period line, hover tooltip, a hidden data table for screen readers), themed
from the tokens like `TrendChart`. No new package; ApexCharts was considered and rejected (extra JS library and its
own styling).

Counting: every session at the facility counts, **private profiles and unowned transponders included**, as numbers
only. Riders are distinct stats profiles plus distinct unowned transponders. This differs from the public Today
tiles (public profiles only) on purpose: the facility admin needs the real load on the track.

### When the track is busy

A weekday × hour heatmap of average riders on track over the activity chart's selected period (it was the last 8
weeks before 2026-12-20; owner asked for it to follow the range), weekday hours outside a short period shaded, 06–23 local time (MudBlazor `HeatMap`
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
| Online | `LastSeen` within 5 min. Timing moves `LastSeen` when it handles a passing or a loop status message from the agent (in 30 s steps, `Timing:LastSeenResolution`) |
| Idle | `LastSeen` older, but the agent fetched a message bus token within the last hour (`AgentTokenIssuer.TokenLifetime`, so a running agent fetches at least hourly): the agent runs, the decoder is quiet |
| Offline | neither of the above; error tone |
| Pending / Revoked | from `AgentStatus`; Pending links to the enrollment code |

The online window is a Timing option (`Timing:Overview:OnlineWindow`, default 5 min), not hard-coded. How often an
agent sends loop status is the agent's choice; an agent that sends it every minute reads as Online whenever its
decoder is connected.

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

### Phase 1 as built

- Cards load from the existing BFF routes in parallel, each with its own failure handling, so phase 1 needs no
  composite endpoint; the overview endpoint below moves to phase 3 with the attention list.
- The loop states stay in the WebUI (`LoopHealthView.State`, shared with the loop health page). Timing derives only the
  agent `health`, with the options `Timing:AgentOnlineWindow` (5 min) and `Timing:AgentIdleWindow` (1 h).
- The saved facility is `profiles.admin_facility_preference`, read and written through
  `/api/profiles/me/preferences/admin-facility` (BFF `/api/profile/preferences/admin-facility`).

### Phase 2 as built

- The series takes `bucket`, `count` and `timeZone` instead of `from`/`to`: Statistics returns the last `count` local
  buckets ending with the current one and the `count` before them, so the previous period lines up bucket by bucket.
  The WebUI passes the facility's zone. Ranges: 24 h = 24 hours, 7 and 28 days, 12 months = 52 weeks.
- No cache: only facility admins read these, once per facility or range change. Contract:
  [statistics-facility-activity-contract.md](../api/statistics-facility-activity-contract.md).
- Tiles: On track now, Riders today (against the same weekday last week, from a 7-day series), Distance today, and
  Timing, whose caption carries agents online and loops OK. The transponders-seen count moved into the Riders and
  results card.
- `ComboChart` (Components/Ui) draws bars, the line and the dashed previous period in SVG; labels, hover areas and the
  tooltip are HTML so text keeps its size on phones; a hidden table carries the data for screen readers.
- The busy heatmap is a CSS grid, 06-23 local widened to any hour with riders, coloured by share of the busiest hour.

### Phase 3 as built

- `GET /api/admin/facilities/{facilityId}/overview` (BFF, `Facility.Overview`, 403 without any facility permission on
  the facility) returns `FacilityOverviewView`: sport since, Website and Info screens subscription, derny and
  transponders-seen counts, info screens, active notices, grant and invite counts, the attention list and the names of
  failed sections. Sections the caller may not read are skipped without a call; each runs with a 5 s limit. The
  facility itself, Agents and loops and the activity reads stay on their own calls.
- The rules live in `WebUI.Mud.Client/ViewModel/FacilityAttention.cs`, shared with the Timing tile (which counts the
  agent, loop and enrollment lines that are not Info):
  - Agent Offline (Error) or Idle (Warning) only when a session ended at the facility within the last hour.
  - Loops of online agents: any loop health state other than OK / no status (Warning), or no passings while another
    loop of the agent had 20 or more (Warning). Offline and idle agents' loops are covered by the agent line.
  - Enrollment code not used (Info), or expiring within a day (Warning).
  - Low battery: transponders whose latest session here raised the battery warning in the last 14 days (Warning).
  - Info screens exist but the Info screens subscription is off (Warning).
  - Facility-wide recomputes queued (Info).
- New Statistics read `GET /api/statistics/admin/facilities/{facilityId}/attention` for the battery, recompute and
  last-passing inputs ([contract](../api/statistics-facility-activity-contract.md#attention)).

### Phase 4 as built

- Option A of the phase 4 mockups (owner, 2026-12-10): each facility page keeps its own Facility picker. The pickers
  read and write one shared choice, `AdminFacilityChoice` (scoped service in `WebUI.Mud.Client/Services`): the URL's
  facility (Overview only), else the choice made in this session, else the one saved on the account
  (`admin_facility_preference`), else the home facility. A specific facility picked on any of these pages becomes the
  shared choice and is saved; "All" is a view, not a choice, and saves nothing.
- Pages that open on the shared choice: Overview, Timing (installations), Loop health (new Facility picker, the Timing
  overview's `facilityId` filter), Transponders seen here, Info screens, Notices, Results moderation, and Access for
  facility access managers (platform access managers keep "Whole platform" first).
- Those pages show "← Overview · facility" (`Components/OverviewBackLink.razor`) to users who can open the Overview.
- Statistics is one rail link under Platform to `/admin/statistics`; `Components/StatisticsTabs.razor` shows the tabs
  Items, Configurations, Recompute and Storage on each of the four pages, whose routes stay as they were.

### BFF: overview (phase 3)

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

1. **Page shell and timing** (WebUI, Timing, Profiles): `/admin` with header, facility picker and the saved facility
   choice (Profiles migration and endpoint),
   Agents and loops card (Timing overview filter and agent fields), Timing tile, link cards from existing endpoints,
   BFF overview without the attention list, new rail and Admin home. Localized strings in both resx files and a
   "What's new" item.
2. **Activity** (Statistics, WebUI): activity series and heatmap endpoints with contract, `ComboChart`, the three
   activity tiles, the busy heatmap.
3. **Needs attention** (BFF, Timing): the rules above in the BFF overview, shared with the Timing tile.
4. **Tidy the rest** (WebUI): Statistics tabbed page, "← Overview" back links, remove the per-page pickers' own
   memory in favour of the shared choice.

Each phase is one PR into develop with screenshots (desktop light and dark, phone in Norwegian).

## Decisions (confirmed 2026-12-09)

1. **Rail for facility admins**: Overview, Timing, Info screens and Notices stay on the rail; the rest are cards.
2. **Activity counts**: the admin chart counts private profiles and unowned transponders, as numbers only.
3. **Remembering the facility**: saved on the account in Profiles, starting from the home facility; no cookie.
4. **Agent status**: Online when a passing or loop status arrived within 5 minutes, Idle when only a token fetch
   within the last hour shows the agent running, Offline otherwise.
5. **Chart**: our own SVG `ComboChart` (riders as bars, distance line on a second axis, previous period dashed).
6. **Busy heatmap**: included in phase 2.
