# Rider pages under /me

Owner request (2026-12-09): clean up the athlete pages the same way as the facility admin overview
([facility-admin-overview-plan.md](facility-admin-overview-plan.md)): move the rider's own pages under `/me`, give them
a landing page, and cut menu clutter. Old routes keep working through redirects.

Status: plan only; owner questions open (see Questions). Mockups (invented data) are in the project files under
`rider-overview/`: desktop light and dark, and phone.

## Summary

- **`/me` becomes the home of My riding**: a landing page with a live banner while the rider is on track, four
  activity tiles, the latest session, personal bests, distance per week, recent sessions, and small cards for
  transponders, coaches, riders you coach and account settings.
- **Every rider page moves under `/me`**: `/me/sessions`, `/me/personal-bests`, `/me/live`, `/me/transponders`,
  `/me/account`. Coach views move out of the `?rider=` query into their own `/coach` area.
- **Less menu**: the My riding sub-navigation goes from Live, Sessions, Personal bests, Transponders to Overview,
  Sessions, Personal bests, Live (plus Coaching for coaches). The account menu drops its five duplicated rider links
  and keeps My riding, Account settings and Sign out.
- **Old URLs redirect** on the server (308, query kept), so bookmarks, notices, invite links and shared session links
  keep working.
- One new Statistics read (rider activity series) and one BFF composition endpoint. No migrations, messages or
  topology changes.

## What exists today

### Routes

| Route | Page | Notes |
| --- | --- | --- |
| `/live` | `Pages/Live.razor` | `?rider=` for coaches (`CoachRiderSwitcher`) |
| `/live/squad` | `Pages/LiveSquad.razor` | `?riders=a,b`; coaches only |
| `/sessions` | `Pages/Sessions/Index.razor` | `?rider=` for coaches |
| `/sessions/{id}` | `Pages/Sessions/Detail.razor` | `?rider=`; FIT, TCX and CSV downloads |
| `/personal-bests` | `Pages/PersonalBests.razor` | `?rider=` for coaches |
| `/transponders` | `Pages/Transponders.razor` (`TransponderManagement`) | claim, register, battery and strength warnings |
| `/transponders/{id}` | `Pages/TransponderStatus.razor` | shared with admins (back link to `/admin/timing/transponders`) |
| `/profile` | `Pages/Profile/Index.razor` | tabs `display`, `privacy`, `security` (`?tab=`; `linked` maps to security) |
| `/invite/{token}` | `Pages/AcceptInvite.razor` | coach invites continue to `sessions?rider=` |

`AppAreas.FromPath` puts live, sessions, personal bests and transponders in **My riding**; `/profile` is in no area,
so the account page highlights nothing in the app bar.

### Navigation

- **App bar**: Results, My riding (opens `/sessions`), Admin.
- **My riding sub-navigation** (`MainLayout.MyRidingLinks`, desktop): Live, Sessions, Personal bests, Transponders.
- **Account menu** (avatar): Account, Live, My sessions, Personal bests, My transponders, Sign out. Five of its six
  links repeat the sub-navigation.
- **Phone drawer** (`NavMenu ShowAll`): Results group, then My riding group with Live, Sessions, Personal bests,
  Transponders, Account, then language/theme and sign out. Account appears twice (drawer and avatar menu).
- **Coaches** switch rider on Live, Sessions and Personal bests with `CoachRiderSwitcher` (Me or a coached rider),
  which puts `?rider=` in the URL. Squad live is a button on Live. "Riders I coach" is also listed on Account →
  Privacy (`CoachAccessSettings`).

There is no page that answers "how is my riding going": a rider who signs in lands on Today (public, facility wide)
and has to open Sessions and Personal bests separately.

### Data that already exists

| Card | Source today | Notes |
| --- | --- | --- |
| Live banner | Statistics `GET /me/live/session` (BFF `/api/me/live` stream) | Session summary while live, null otherwise |
| Latest and recent sessions | `GET /me/sessions?offset=0` (`RiderSessionSummaryDTO`) | Newest first; distance, moving time, speeds, items |
| Latest session bests | `GET /me/sessions/{id}` (`RiderSessionItemBestDTO.IsPersonalBest`, previous best) | Samples for the speed trace from `/samples` |
| Personal bests, lap count | `GET /me/personal-bests` (`RiderPersonalBestsDTO`) | `Best.TimeEnd` gives "New" for recent PBs; `LapCount`, `LapDistanceMetres` |
| Transponders | BFF `/api/transponders` (personal) with health | Low battery, weak reads |
| Coaches and invites | BFF `/api/access/...` (`CoachAccessSettings`) | |
| Riders you coach | Statistics `GET /me/coached-riders`, `GET /coach/live` | |
| Home facility | BFF `/api/profile/preferences/home-facility` | |
| Ranking details | BFF `/api/me/ranking-profile` | Empty → setup prompt |

`statistics.riding_session` has `ix_riding_session_owner_time (stats_profile_user_id, time_start)`, which serves a
per-rider series without a new index. What is missing is a **weekly/monthly series** for the tiles and chart.

## New routes

All rider pages live under `/me`; a coach looking at someone else lives under `/coach`. The same page components
serve both: they take an optional rider id from the route instead of the query.

| New route | Was | Page |
| --- | --- | --- |
| `/me` | (new) | Overview (landing) |
| `/me/sessions` | `/sessions` | Sessions list |
| `/me/sessions/{id}` | `/sessions/{id}` | Session detail and downloads |
| `/me/personal-bests` | `/personal-bests` | Personal bests |
| `/me/live` | `/live` | Live |
| `/me/transponders` | `/transponders` | Transponders |
| `/me/transponders/{id}` | `/transponders/{id}` | Transponder status |
| `/me/account` | `/profile` | Account, tabs kept (`?tab=display|privacy|security`) |
| `/coach` | (new) | Coaching: riders you coach, squad live, invites |
| `/coach/live` | `/live/squad` | Squad live (`?riders=` kept) |
| `/coach/riders/{riderId}` | (new) | The rider's overview (same component as `/me`, rider sections only) |
| `/coach/riders/{riderId}/sessions[/{id}]` | `/sessions[/{id}]?rider=` | |
| `/coach/riders/{riderId}/personal-bests` | `/personal-bests?rider=` | |
| `/coach/riders/{riderId}/live` | `/live?rider=` | |

- Admins open transponder status at `/admin/timing/transponders/{id}` (same component, admin back link), so
  `/me/transponders/{id}` is only the owner's view.
- `/invite/{token}` stays; a coach invite continues to `/coach/riders/{riderId}`.
- The BFF API is under `/api/me` and `/api/riders/{id}`, so page routes under `/me` do not collide with it. No API
  route changes.

### Redirects

One table (`LegacyRiderRoutes`) maps old paths to new ones, used in two places:

1. **Server**: `app.MapGet` endpoints in WebUI.Mud answer the old paths with 308 to the new path, query string kept,
   and `?rider={id}` turned into the `/coach/riders/{id}/...` form. This covers bookmarks, notices with typed links,
   shared session links and external links, before Blazor routing.
2. **Client**: all in-app links (`RiderSessionRoutes`, `RiderLiveRoutes`, `TransponderManagement`,
   `AcceptInvite.ContinueUrl`, What's new items) move to the new routes in the same PR, and a unit test fails if a
   `.razor` file still links to an old route.

`/profile?tab=linked` keeps mapping to `/me/account?tab=security`. The redirects stay until the owner decides to drop
them (no expiry needed; they cost nothing).

## The landing page (`/me`)

Title "My riding" (the sport-specific key, "My skating" on skating hosts). Layout on a 12-column grid (mockup
`desktop-light.png`); on phones every card is full width in the order below (`phone-light.png`).

### Header

- "Hi, {first name}" (from the display name), home facility chip and the sport. "Account settings" button on the
  right (hidden on phones; the cards and drawer carry it).

### Live banner

Shown only while `GET /me/live/session` returns a session: "On track now at {facility}", riding time, distance, last
lap, and "Open live". The page polls the snapshot every 30 s while visible (the SSE stream stays on the Live page;
the landing page should not hold a stream open). Hidden when the facility has live timing off (#340).

### Setup prompt

One line, only when something is missing, first match wins:

1. No transponder → "Add your transponder to start recording sessions" → `/me/transponders`.
2. No home facility → "Choose your home facility" → Account → Display.
3. No ranking details → "Add your birth year and gender to appear in age group rankings" → Account → Privacy.

Dismissable per item (saved in the browser; it comes back on another device, which is fine for a hint).

### Tiles (StatTile)

1. **This week**: distance, with the change against last week. Weeks start Monday in the home facility's time zone
   (fallback: the user's display time zone).
2. **Sessions this week**: count, moving time as caption.
3. **This month**: distance, with sessions and moving time as caption.
4. **Laps all time**: `LapCount` from personal bests, `LapDistanceMetres` as caption. Sports without laps show
   total distance instead.

Distances follow the km rule from #274 and the user's units.

### Latest session

Date, time span and facility; distance, moving time, average and max speed; a small speed trace from the session's
samples (invalid samples dropped as on the session page); and the best of each item ridden with a PB badge when
`IsPersonalBest`, else the previous best. "Open session →". A rider with no sessions sees an empty state that points
at transponders and Today.

### Personal bests

The five items the rider has ridden most (by `ValidCount`), each with the best time, when and where, and a "New"
chip when set in the last 30 days. Recent PBs sort first. "All →" opens `/me/personal-bests`.

### Distance per week

Bars of distance per week for the last 12 weeks (default) or per month for the last 12 months; tooltip with sessions
and moving time. Single series, so the existing `MudChart` bar chart is enough. If the admin `ComboChart` (facility
admin plan phase 2) has landed by then, it is used for consistency, without the second axis.

### Recent sessions

The five newest sessions after the latest: date, facility, distance; "All →".

### Small cards

| Card | Content | Shown when |
| --- | --- | --- |
| Transponders | Each owned transponder with OK / Low battery / Weak reads chip; Manage → | always (empty: Add transponder) |
| Coaches | Active coaches with end date, pending invites count; Privacy → | always |
| Riders you coach | Coached riders, "On track" chip from the squad snapshot, last ridden; Squad live → | the user coaches someone |
| Account | Display and language, Privacy and rankings, Security and tokens | always |

## Coaching area (`/coach`)

Shown in the My riding sub-navigation only for users who coach someone (`/me/coached-riders` non-empty).

- `/coach`: riders you coach as cards (name, on track now, last session date, this week's distance), Squad live
  button, and pending coach invites you sent.
- `/coach/riders/{id}`: the landing page for that rider: tiles, latest session, personal bests, distance per week,
  recent sessions. The rider's own cards (transponders, coaches, account, setup prompt) are left out.
- The rider pages under `/coach/riders/{id}/...` keep `CoachRiderSwitcher`, now switching the rider in the path; "Me"
  goes to the `/me` equivalent.
- "Riders I coach" leaves Account → Privacy (it lives on `/coach`); Privacy keeps "My coaches".

## Menu changes

```text
App bar:        Results   My riding (→ /me)   Admin
My riding:      Overview  Sessions  Personal bests  Live  [Coaching]
Account menu:   My riding · Account settings · [Coaching] · Sign out
Phone drawer:   Results group; My riding group = Overview, Sessions, Personal bests, Live, [Coaching];
                Account settings once, at the bottom next to Sign out
```

- **Transponders** leave the sub-navigation: they are set up once and then only matter when something is wrong, which
  the Transponders card and the setup prompt show. They stay one click away from the Overview and the account menu.
- **Account** joins My riding (`AppAreas` treats `/me/**` and `/coach/**` as My riding), so the app bar highlights it.
- The avatar menu goes from 7 entries to 3 (4 for coaches); the drawer's rider group from 5 to 4 (5).

## New endpoints

All times UTC, distances in metres, durations as `TimeSpan`, per the repository conventions. Each comes with its
`api/*-contract.md` update and regenerated OpenAPI document.

### Statistics: rider activity series (phase 1)

`GET /me/activity?from&to&bucket=day|week|month&timeZone=` and the coach mirror
`GET /riders/{riderId}/activity?...` (same access check as the other `/riders/{id}` reads).

```text
RiderActivitySeriesDTO(
  DateTimeOffset From, DateTimeOffset To, string Bucket, string TimeZone,
  IReadOnlyList<RiderActivityBucketDTO> Buckets)   // Start (UTC instant of local bucket start), Sessions, DistanceMetres, MovingTime, TimeOnTrack
```

- One SQL pass over `riding_session` on `ix_riding_session_owner_time`, grouped by
  `date_trunc(bucket, time_start AT TIME ZONE tz)` (weeks start Monday, ISO). Sessions count in the bucket they start
  in. Verified on PostgreSQL 18 with `EXPLAIN` in the PR.
- Limits: day ≤ 92 days, week ≤ 400 days, month ≤ 5 years. 60 s cache per (rider, range, bucket); the rider's own
  writes are rare enough that a short cache is fine, and a live session shows in the banner anyway.
- Only facilities the rider may see count, as for sessions (facility subscription gate).

### BFF: overview (phase 1)

`GET /api/me/overview` (and `/api/riders/{riderId}/overview` for coaches) composes the page in one call: live
snapshot, tiles (from the activity series: this week, last week, this month), latest session with bests, top
personal bests, the next five sessions, transponders with health, coaches and invites counts, coached riders, and the
setup prompt. Each section loads in parallel with its own timeout and comes back `null` with an error flag when its
module is slow, like the admin overview, so one module never blanks the page. The chart loads on its own (range
switch). The live banner refreshes on its own every 30 s.

## Phases

1. **Overview page** (Statistics, BFF, WebUI): rider activity series with contract, BFF overview, `/me` landing page
   with every card, Overview as the first sub-navigation item and the target of the My riding button. Old pages stay
   where they are. Localized strings in both resx files and a What's new item.
2. **Move under /me** (WebUI): new routes for sessions, personal bests, live, transponders and account; admin
   transponder status route; server redirects and the old-link test; account menu and drawer trimmed;
   `AppAreas` updated.
3. **Coaching area** (WebUI, BFF): `/coach`, `/coach/live`, `/coach/riders/{id}/...` with the rider overview;
   `?rider=` redirects; invite continue URL; "Riders I coach" off Account → Privacy.

Each phase is one PR into develop with screenshots (desktop light and dark, phone in Norwegian). Phases 1 and 2 can
also ship as one PR if preferred; phase 3 depends on 2.

## Questions (with recommendations)

1. **Coach views**: move them to `/coach/riders/{id}/...` (recommended: `/me` always means me, URLs are shareable
   between coaches, and the Coaching area gets a home), or keep `?rider=` on the `/me` pages?
2. **Transponders in the menu**: off the sub-navigation, reachable from the Overview card, setup prompt and account
   menu (recommended), or keep them as a fifth sub-navigation item?
3. **Account under My riding**: `/me/account` in the My riding area (recommended), or keep Account outside any area
   at `/me/account`?
4. **Where riders land after sign-in**: keep Today (`/`) as the start page for everyone (recommended: it is the
   public front page and shows the track; the My riding button is one click), or send signed-in riders to `/me`?
5. **Week start and time zone for tiles**: Monday weeks in the home facility's zone, falling back to the display
   time zone (recommended), or always the display time zone?
6. **Redirect lifetime**: keep the old routes redirecting indefinitely (recommended; no cost), or remove them after
   the next stable release?
