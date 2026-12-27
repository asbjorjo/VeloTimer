# Challenges, teams and trophies

Status: phases 1 (core and administration), 2 (riders), 3 (info screens) and 4 (teams) implemented, and from phase 5 goals for teams and copying teams. The rest of phase 5 is planned. How it works now is in the
[guide](guides/challenges.md) and the [contract](../api/challenges-contract.md). Requested by the owner on 2026-12-27, who
confirmed every recommendation the same day (see [Decisions](#decisions)). Surveyed `develop` at 2.17.0 on 2026-12-27.

## Summary

Add a **Challenges** module that owns the challenges, who takes part, the teams, the final results and the trophies.
Statistics keeps doing all the counting and gets one new read that returns a score per rider for a period.

- **Most of the counting exists.** Statistics already ranks lap count, distance and best time per rider for any period, at one
  facility. What is missing is everything around it: a stored challenge, sign-up, teams, several facilities, a frozen
  result and an award.
- **Scores stay live until the challenge is settled, then they are frozen.** Two days after the end (adjustable), the
  final result is saved and trophies are given out. Later recomputes, renames or deleted facilities never change them.
- **One set of rides feeds both rankings.** A challenge can rank riders, teams or both. A rider's laps count for
  themselves and for their team.
- **Riders follow progress on the website, and facilities show rankings on info screens** through a new panel kind.
- **A challenge can cover a past period.** This Christmas's lap challenge can therefore be created afterwards and still
  give trophies.

The first usable version is phases 1 to 3: individual challenges with trophies, on the website and on screens. Teams are
phase 4.

## What exists today

| Need | Today | Gap |
| --- | --- | --- |
| Lap count and distance in a period | Statistics `/public/facilities/{id}/lap-totals`, and `/public/lap-totals` over all facilities. Reads the hourly rollup `statistics_entry_hour`, so a season is as cheap as a week | No chosen group of facilities, at most 50 rows, no rider ids |
| Best time in a period | `/public/facilities/{id}/leaderboard` (`RiderBest`, one index probe per rider and facility) | One facility per request, although `RiderBest` itself takes several |
| A period challenge | An info screen panel with a custom period (`fixedWindow`), such as `sola-lap-challenge` before phase 3 | Exists only as screen settings: no sign-up, goal, rider page or stored result |
| Result that stays the same | None. Every ranking is computed when it is read | A late passing, a configuration change or an ownership change can alter a finished challenge |
| Teams | None. Access knows platform, facility and rider only | New |
| Awards | None | New |
| Telling a rider something | Notifications `SendUserNotification`: safe to repeat, English and Norwegian, used by battery warnings | Reuse |
| Admin per facility | `facility-admin` grants in Access | New permission |

Size today: Vår Energi Arena Sola is the only facility VeloTime publishes. From 24 December to midday on 27 December it had
73 public sessions by 44 riders, and 593 sessions by 92 riders over the last month. Challenges across facilities have to be
designed in from the start, but nobody can use them until a second facility is live.

## What other services do

| Service | Relevant behaviour | What we take from it |
| --- | --- | --- |
| [Strava group challenges](https://support.strava.com/en-us/articles/15401736-group-challenges) | Four types: most activity, fastest effort, longest single activity, and a shared group goal without a ranking | Metric and goal are separate choices; a shared goal is a cheap addition |
| [Strava challenges](https://support.strava.com/en-us/articles/15401916-strava-challenges) | Riders join. Activities hidden from others count for the rider's own progress but not on the leaderboard. Completion badges go to a Trophy Case | The same rule for riders with private statistics; trophies collected on one page |
| [Garmin badge challenges](https://www.garmin.com/en-US/blog/general/garmin-connect-challenges/) | Riders opt in; the badge is given at the end of the period | Trophies at the end, not in the middle |
| [Big Team Challenge](https://help.bigteamchallenge.com/en/articles/152968-how-do-the-average-leaderboards-work) | Team average is divided by members with any distance, so idle members do not pull it down | Plain averages need special rules, so we avoid them |
| [MoveZengo](https://support.movezengo.com/article/79-team-result-aggregation) | Total or average, team size limits, or only the best X members count | "Best X members" is the fairest rule for teams of different sizes |

## How a challenge works

### Settings

| Setting | Choices | Notes |
| --- | --- | --- |
| Where | One facility, selected facilities, or all | All means every facility with an active Website subscription. One sport per challenge |
| When | Start and end, in one time zone | Stored in UTC. Defaults to the facility's zone. A ride counts when it **ends** inside the period, as on today's boards |
| What | A metric, see below | Time metrics also need a statistics item |
| Who | **Riders join**, or **everyone who rides** | "Everyone" counts all riders with public statistics, like the Christmas screen. Team challenges always need joining |
| Rankings | Riders, teams, or both | |
| Goal | None, or up to three levels | For example 100, 200 and 300 laps. Teams can have goals of their own |
| Trophies | Goal levels, top three, or both | |

Name and description are entered in English and Norwegian, like notices.

### Metrics

| Metric | Source | Phase | Comment |
| --- | --- | --- | --- |
| Laps | Hourly rollup | 1 | Not fair across tracks of different length |
| Distance | Hourly rollup | 1 | The default when more than one facility is chosen |
| Active days | Hourly rollup, distinct local days with a lap | 1 | Rewards turning up rather than strength |
| Best time for an item | `RiderBest` | 1 | Derny-paced times and periods left off leaderboards do not count. Across facilities the editor warns that tracks differ |
| Number of results for an item | Hourly rollup | 5 | For example, most 200 m efforts |
| Riding time | `riding_session.moving_time` | 5 | A session that crosses the start or end needs a rule |
| Improvement | Best time in the period against the rider's best before it | 5 | Good for mixed groups; needs a rule for riders with no earlier time |

Manually invalidated results, and results from before a facility's official opening, never count. Both rules already exist
in Statistics.

### Joining

- A rider can join until the challenge ends, and everything they rode in the period counts from the start. The score then
  depends only on the period and the member list, never on when someone clicked Join.
- Laps on a transponder claimed late also count, as long as the claim happens before the result is final and its
  ownership is dated back to cover the rides.
- Riders with private statistics may join. They see their own progress, can earn goal trophies and count in their team's
  total, but are not listed or ranked. The Join dialog says this, including that a small team's total can reveal their share.
- Leaving removes the rider from rankings at once.

### Teams

Teams belong to one challenge. "Copy challenge" copies the team settings and, when asked, the teams by name. The copies have
no members, because riders choose themselves what they take part in: each one points to the team it came from, and whoever
was on that team is put back when they join before the start.

- A rider creates a team and becomes captain, then shares an invite link. An admin can also create teams and move riders.
  Invite links avoid a searchable user list, the same choice as for coach invites.
- A rider is in at most one team per challenge, enforced by the database.
- Teams lock at the start by default. After that only an admin can move someone; the rider's whole score moves with them.
- The challenge sets the largest team size.
- **Total**: the sum of all members' scores. Suits equal teams.
- **Best N members**: only the N highest scores count. Suits uneven teams. For best time it is the average of the N
  fastest members, and a team needs N members with a time to be ranked.
- Admins can rename or remove a team with an unsuitable name.

### From start to trophy

| State | When | What happens |
| --- | --- | --- |
| Draft | Until published | Only admins see it |
| Upcoming | Published, before the start | Joining and team building are open |
| Running | From start to end | Standings update about once a minute. Metric, period, places and goals are locked; to change them, cancel and copy |
| Settling | 48 hours after the end, or after publishing when the period was already over | Standings are marked provisional. Late passings and corrections still count |
| Final | After settling | Result frozen, trophies given, riders notified |
| Cancelled | Any time before final | Kept for the record, no trophies |

An admin can finish early or hold the result while something is checked. Finishing also waits while Statistics still has
recomputes queued for the facilities and period, and while Statistics cannot be reached.

Settling is needed because an agent that was offline sends its passings later, and Statistics corrects results of any age.
Without a freeze, a layout correction in March could take a trophy away from December's winner.

### Ties

Equal scores share a rank and both riders get the trophy (1, 1, 3), as on every other VeloTime ranking.

## Trophies

- **Goal** trophies, one for the highest level reached: everyone who gets there, and every member who contributed to a team
  that reached a team goal.
- **Placement** trophies for first, second and third, for riders and for teams. Every member who contributed to the
  team's score gets the team's trophy.

A trophy is a stored copy, not a link: challenge name, places, period, metric, score, rank, team name and artwork are saved
with it. It survives recomputes, renamed or removed facilities, and an ended subscription. A challenge that has given out
trophies can be archived, never deleted. Only a platform admin can withdraw a trophy, with a reason; the row is kept.

Riders find them at `/me/trophies`, with the latest on the `/me` overview. During the challenge a rider who reaches the goal
sees "Goal reached" straight away; the trophy itself comes when the result is final, so it never has to be taken back.

Artwork starts as a built-in set, by metric and gold, silver, bronze or goal, drawn from the theme's colours. A facility's
own badge or sponsor logo can follow in phase 5, reusing the image and SVG checks in Displays.

There is no public rider page today, so other people see a trophy only on the challenge's result page. A shareable picture
is a phase 5 option.

## Architecture

A new module, shaped like Conditions and Export: core, API, client, interface and migration projects, with a background
worker inside the API and no separate processor.

**Why not inside Statistics.** Statistics rows are derived, and the recompute worker may replace them at any time. Trophies,
teams and sign-ups are the opposite: written once and kept. A separate schema makes that boundary hard to break by accident.
The price is one more API to run (two pods in production; the small APIs request 192 MiB each) plus one database grant and
one Keycloak service client.

**Why not a stream of result events.** Statistics announces sessions (`RidingSessionChangedV1`) when they are created and when
they change after closing, but not while they grow, so events alone would not keep a ranking live. Counting from events
would also have to undo every recompute. Asking Statistics for the current score is always right and needs no topology change.

```mermaid
flowchart LR
  S[(Statistics)] -- scores per rider --> C[Challenges worker]
  C --> D[(challenges schema)]
  D --> W[WebUI: challenge pages, /me]
  D --> P[Displays: challenge panel]
  C -- result final --> N[Notifications]
```

### New read in Statistics

`POST /challenge-scores`, for the Challenges service client only (new permission `statistics.scores.read`):

- **In:** metric, item, facility ids, UTC start and end, time zone (for active days), whether to leave out derny-paced
  results, and either a list of rider ids or "all public riders".
- **Out:** per rider: id, score, laps, distance, when a best time was set, and whether their statistics are public. Also
  whether recomputes are still queued for that scope. A second read, `POST /challenge-scores/rider-names`, gives the names, and
  `GET /challenge-scores/items/{itemId}` an item's name.

It reuses `LapDistance`, `RiderBest`, `EntryHourWindow` and the official opening filter, so a challenge and a leaderboard
cannot disagree. Like the other reads, its queries need PostgreSQL 18 tests with production-like data.

### Standings

Every minute the worker refreshes challenges that are running or settling, with one read per challenge. It takes a row lock so
two replicas never do the same work, and stores the scores. Website and screens read the stored standings, so extra viewers
add no load on Statistics, and a Statistics outage shows the last standings with their time.

### Data (schema `challenges`)

| Table | Holds |
| --- | --- |
| `challenge` | Texts, sport, metric, item, period, time zone, enrolment, rankings, team rule and goals, state, version |
| `challenge_facility` | The chosen facilities; for "all", the ones actually counted, saved when the result is final |
| `challenge_goal` | Up to three levels for riders |
| `challenge_team` | Name, captain, invite token, score, rank, goal level and the team it was copied from. The token is kept readable so the captain can share the same link again. Name unique within the challenge |
| `challenge_participant` | Rider, team, joined and left times. Unique on challenge and rider |
| `challenge_score` | Current score per rider, replaced on refresh |
| `challenge_result` | Frozen score and rank per rider; a team's stay on its own row |
| `trophy` | The copy described above. Unique on challenge, rider and kind, so finishing twice gives nothing twice |
| `challenge_audit` | Who published, held, moved riders, finished or withdrew, and when |

Results hold rider ids and look names up when shown, so a rider who goes private later disappears from old public results
but keeps the trophies.

### Access

| Who | May |
| --- | --- |
| Facility admin (new `challenges.manage` on the facility) | Run challenges at that facility only |
| Platform admin | Run any challenge, including across several or all facilities, and withdraw trophies |
| Signed-in rider | See challenges, join, create a team |
| Signed-out visitor | Info screens only |

The last row follows the rule of 2026-12-25 that signed-out visitors see only Today, Hall of Fame and the facility list. A
challenge at a facility without an active Website subscription is hidden, but trophies already given stay visible to their
owner.

## What riders, facilities and admins see

- **`/challenges`**: running, upcoming and finished challenges, filtered by facility, with a Join button.
- **`/challenges/{id}`**: rules, the rider's own score, rank, distance to the next place and to the next goal, then the
  rider and team rankings. After the end it becomes the result page.
- **`/me`**: a card for each challenge the rider is in, with a progress bar, and their latest trophies.
- **Info screens**: a new panel kind `challenge` with the challenge, view (riders, teams or progress to a goal) and number
  of rows. The editor lists only challenges that include the screen's facility. After the end the panel shows the winners
  until the screen is changed. Works on basic screens without JavaScript too.
- **`/admin/challenges`**: list and editor, in the facility group of the admin menu. Participants, teams, hold, finish and
  history sit on the challenge's page.

A notice goes to each trophy winner. A coach sees the rider's challenges and trophies under `/coach/riders/{id}`.

## Phases

Each phase works on its own and is one or two pull requests into `develop`.

| Phase | Scope | Size |
| --- | --- | --- |
| 1. Core | Module, schema, `challenge-scores` read, worker, states, freezing, trophies, admin list and editor. Individual challenges with laps, distance, active days and best time | Large |
| 2. Riders | `/challenges`, joining, progress on `/me`, `/me/trophies`, notices, coach view, privacy page text | Medium |
| 3. Info screens | `challenge` panel, editor, basic screens; the seeded Christmas screen uses a real challenge | Small |
| 4. Teams | Teams, invite links, locking, both team rules, team trophies, team views on website and screens | Medium to large |
| 5. Later, when wanted | Done: goals for teams, copying teams to a new challenge. Left: more metrics, shared goal for everyone, women's, men's and age group winners, own badge artwork, shareable picture, saved facility groups, MCP tools | Small each |

Several facilities and "all" are in the model and API from phase 1. Phase 1 also needs velotime-infra: the Helm values, schema
grant, secrets and Keycloak service client, as for Export.

Deploy order in phase 1: Challenges migration, Access and Statistics APIs, Challenges API, then WebUI. All schema changes are additive.

## Risks

- **Fair play.** Lending a transponder gives someone else's laps to its owner. Nothing in the timing data shows this, so
  admins need the hold step before trophies.
- **Lap count against lap length.** With several facilities, laps favour the shortest track. The editor suggests distance.
- **Season-long challenges at all facilities** read more rollup rows each minute than any info screen does now. Measured in
  phase 1 on 1.8 million generated results for 500 riders (PostgreSQL 18, production's planner statistics): laps,
  distance and active days take under 0.1 s for a week, 90 days or a year, at one or two facilities. A best time over a
  week took 7 s, because the planner misjudged the index; it now walks the best-time index like the age-group boards
  (25 ms). So long challenges refresh every minute too.
- **Screen names.** Team names are free text on a public screen. Admin rename and remove must ship together with teams.

## Tests that decide it works

- A replay, a configuration change or a new owner after the result is final changes neither ranks nor trophies.
- Finishing twice, or on two replicas at once, gives each trophy once.
- A late passing during settling changes the provisional and the final result.
- A challenge over two facilities equals the sum of the two single-facility challenges, for laps and distance.
- A private rider never appears in any ranking, page or screen, but counts in their team.
- A challenge ranking equals the info screen leaderboard for the same period, facility and metric.
- Start and end are right across a daylight saving change.

## Decisions

Confirmed by the owner on 2026-12-27.

1. **Who takes part.** Each challenge chooses between "riders join" (the default) and "everyone who rides".
2. **Riders and teams together.** Two rankings side by side, fed by the same rides. No mixed ranking.
3. **Who creates challenges.** Facility admins for their own facility, platform admins across facilities. Riders cannot
   make their own private challenges.
4. **How teams are made.** Riders make them and invite by link, and admins can correct them. Teams lock at the start.
5. **Trophies.** Given automatically 48 hours after the end, unless an admin holds the result.
6. **Signed-out visitors.** They cannot open challenge pages, only info screens, as for other named results.
7. **Subscription.** Part of the Website subscription for now, with no separate switch.
