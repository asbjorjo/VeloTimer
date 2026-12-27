# Challenges API contract

Phases 1 to 4 of [docs/challenges-plan.md](../docs/challenges-plan.md): challenges for riders and teams, their standings, final
results and trophies, run by administrators, joined by riders and shown on info screens. The OpenAPI specification is [specs/challenges.yaml](specs/challenges.yaml); the NSwag
client is `Module.Challenges.Client` (`AddChallengesClient()`, service `module-challenges-api`). DTOs, limits and codes live
in `Module.Challenges.Interface`, and the generated client uses them directly.

## Administration routes

All under `/api/challenges/administration`, policy `Challenges.Admin` (`challenges.manage` on any facility), `no-store`.
Every operation then needs the permission on **every** facility the challenge counts; one at all facilities needs the
platform. Otherwise 403 `challenges.forbidden`. The list leaves out what the caller does not run.

| Route | Result |
| --- | --- |
| `GET ?facilityId=` | `ChallengeSummaryDTO[]`, newest period first; with a facility, those that count it (all-facility ones included). Archived ones are included and marked |
| `POST` | 201 draft from `ChallengeDraftDTO` |
| `GET /{id}` | `ChallengeAdministrationDTO` |
| `PUT /{id}` | `UpdateChallengeRequest(expectedVersion, challenge)`. Once started, only the texts and `settlingHours` may differ, else 409 `challenges.locked`. Final and cancelled ones: 409 `challenges.wrong_state` |
| `DELETE /{id}` | 204, drafts only |
| `POST /{id}/copy?teams=` | 201 new draft with the same settings. With `teams=true` also the teams by name, without members and with new invite tokens |
| `POST /{id}/publish` | Checks facilities and item again. A challenge riders join must not have ended (`enrolment`: `already_ended`) |
| `POST /{id}/cancel` | Any published challenge that is not final |
| `POST /{id}/hold`, `/release` | Keeps the result from becoming final. Holding also withdraws a request to finish |
| `POST /{id}/finish` | Settling and not held: the result becomes final from the next reading |
| `POST /{id}/archive`, `/restore` | Final or cancelled ones |
| `GET /{id}/standings` | `ChallengeStandingsDTO`: the current standing or, when `isFinal`, the frozen result; at most 500 riders |
| `GET /{id}/trophies` | Every trophy given, withdrawn ones included; `withdrawnReason` for platform admins only |
| `POST /{id}/trophies/{trophyId}/withdraw` | 204; platform admins only, `reason` required. The row is kept, so the trophy cannot be given again |
| `GET /{id}/teams` | `ChallengeTeamsAdministrationDTO`: the teams, and the riders who have joined with their team. Private riders have no name or score. Invite tokens only while the teams are open |
| `POST /{id}/teams`, `PUT /{id}/teams/{teamId}`, `DELETE /{id}/teams/{teamId}` | Make, rename or remove a team. Members of a removed team stay in the challenge. These and the next route answer with the teams again |
| `PUT /{id}/teams/riders/{participantId}` | Moves a rider with their whole score to `teamId`, or out of their team when it is null. The team they leave gets a new invite token |
| `GET /{id}/history` | What happened, newest first; `actor` is null for VeloTime itself |

Actions take `ChallengeActionRequest(expectedVersion, reason?)`. A stale version is 409 `challenges.version_conflict`: the
version counts admin changes and the final result, not refreshed standings.

Team changes need no version and are allowed from publishing until the result is final, also after the start; a name can be
changed even then. Otherwise 409 `challenges.wrong_state`. Each is written to the history.

Problems use `ProblemDetails` with a `code` (`ChallengeErrorCodes`); validation problems have
`errors: { field: [code] }` with `ChallengeFieldCodes`. 503 `challenges.dependency_unavailable`: Facilities or Statistics
could not be reached.

## Rider routes

All under `/api/challenges`, for any signed-in user. The rider is the token's subject; service accounts get 403. Answers are
`no-store` and carry the caller's own progress.

| Route | Result |
| --- | --- |
| `GET ?facilityId=` | `RiderChallengeDTO[]`, the one that ends last first, at most 200. Not drafts, cancelled or archived ones |
| `GET /{id}` | `RiderChallengeDTO`, cancelled and archived ones included |
| `GET /{id}/ranking` | `ChallengeRankingDTO`: names, never rider ids; `isMe` marks the caller. At most 500 riders. `teams` lists every team, before the start too, and is null in a challenge without; `rows` is empty when only teams are ranked |
| `PUT /{id}/participation` | Joins until the end. Joining twice changes nothing |
| `DELETE /{id}/participation` | Leaves until the result is final, and removes the caller's score at once. Leaving twice changes nothing |
| `GET /{id}/team` | `ChallengeTeamDTO`: the caller's team and its members, else 404. `inviteToken` only for the captain and until the start |
| `POST /{id}/team` | Makes a team from `ChallengeTeamNameRequest` with the caller as captain, and joins the challenge if need be |
| `PUT /{id}/team` | Renames it; captain only |
| `DELETE /{id}/team` | 204. Leaves the team, not the challenge |
| `POST /{id}/team/preview` | `ChallengeTeamInviteDTO` for a `ChallengeTeamTokenRequest`; 404 when the token leads nowhere |
| `POST /{id}/team/join` | Joins the team, and the challenge if need be |
| `POST /{id}/team/invite` | A new invite token; the old one stops working. Captain only |
| `DELETE /{id}/team/members/{memberId}` | Takes a member off the team and replaces the token. Captain only |
| `GET /me/challenges` | Those the caller takes part in that are not final, the one that ends first first |
| `GET /me/trophies` | `RiderTrophyDTO[]`, latest first, without withdrawn ones |
| `GET /riders/{riderId}/challenges`, `/trophies` | The same for the rider or a coach with `rider.view` on them, else 403 |

A challenge is 404 `challenges.not_found` for riders while it is a draft, or when it names its facilities and none of them
has an active Website subscription. One at all facilities is always shown. Trophies are listed regardless. Joining or leaving one that riders do not join, or in the wrong state,
is 409 `challenges.wrong_state`.

`progress` is null when the caller does not take part. `score` and `rank` are null until the first reading with a ride in it,
and `rank` stays null for a private rider and when only teams are ranked. `nextRank` and `nextRankScore` are the place just ahead and the score it has.

Joining, leaving and storing a reading take the same row lock. A reading that began before someone left does not bring them
back, and one that began before someone joined does not make the result final.

Riders can change teams until the start; after that 409 `challenges.teams_locked`. Other refusals are
`challenges.already_in_team`, `challenges.team_full` and `challenges.too_many_teams` (500). When a captain leaves, the
member who has been in the challenge longest takes over, and a team nobody is left in is removed, except a
copied one, which stays for those who were on it before. Leaving the challenge
leaves the team as well.

In a challenge copied with its teams, `previousTeam` names the team the caller was on in the one it was copied from, while
joining still puts them back on it: before the start, when the team has room, and only the first time they join.
`teamCount` counts teams with a member, and from the start the ranking leaves out teams without.

## Info screen route

`GET /api/challenges/screens/{facilityId}/{id}?rows=&teams=` answers `ScreenChallengeDTO` without a token, for Displays, which
decides who may open the screen. It names riders, so it must stay inside the cluster: the Challenges API has no gateway
route, a chart test keeps it so, and WebUI does not relay it.

- 404 `challenges.not_found` for a draft, a cancelled challenge, and one at chosen facilities that
  does not count this one. A challenge at all facilities is answered for any facility id: whether the facility exists and has
  the challenge's sport is not checked here, and the screen editor offers only those in its sport. Archived ones are
  still answered, so the winners stay on the screen. `rows` is 1–48, else 400.
- `state`, both names, `metric`, `itemName`, `from`, `to`, and `goals` with how many have reached each one. They are the goals
  of those the rows rank: the riders' or, with teams, the teams'.
- `riderCount` is the riders who have joined or, when everyone takes part, those with a score. Private riders who joined are
  counted, never named.
- `rows`: the standing or, when final, the result, best first, without rider ids. Empty before the start.
- With `teams=true` in a challenge that has teams, `rows` ranks the teams: `riderName` is the team's name and
  `teamCount` is the teams with a member. It is null when the rows are riders.

## Settings

- **Places:** `facilityIds` of one sport, or `allFacilities`: every facility of the sport whose Website subscription is
  active at a reading between start and end. A facility that has counted, or was chosen, keeps counting when its
  subscription ends. A period that was over before the first reading counts the ones active then. `facilities` in the
  answer lists those counted so far.
- **Period:** `from` (inclusive) to `to` (exclusive) in whole seconds, at most 370 days. A ride counts when it ends inside
  it. It may lie in the past. `timeZone` (IANA) decides where a day starts for active days.
- **Metric:** 0 laps, 1 distance in metres, 2 active days, 3 best time in seconds for `statisticsItemId`. Derny-paced times
  and times in a period a facility keeps off leaderboards
  ([statistics-leaderboard-exclusions-contract.md](statistics-leaderboard-exclusions-contract.md)) never count for a best
  time; laps, distance and active days count them.
- **Goals:** up to three in the metric's unit, returned easiest first.
- **Enrolment:** 0 riders join, 1 everyone with public statistics.
- **Teams:** `teams` is null, or `ChallengeTeamRulesDTO(rule, bestMembers, maximumMembers, rankRiders, goals)`, only when riders
  join (`enrolment`: `needs_joining`). `rule` 0 adds up all members and cannot be used for best time; 1 adds up the
  `bestMembers` best, which for best time is the average of that many fastest, and a team with fewer times has no score.
  A team has at most `maximumMembers` (2 to 100). Such a challenge must be published before its start (`from`:
  `already_started`), so that riders can make teams. Once there are teams, the rules cannot be taken away (`teams`:
  `in_use`), nor the size set below the largest team (`too_few`); a draft's teams, which have no members, go with the rules.
  `goals` are up to three for a team's score, checked as the riders' are (`teams.goals`); leaving them out means none.
- **`settlingHours`:** 0 to 336 from the end, or from publishing (or the last change of the rules before the start) when that is later. The standard is 48.

## States

`Draft` → `Upcoming` → `Running` → `Settling` → `Final`, or `Cancelled`. Only publishing, cancelling and the final result
are stored; the rest follows from the clock.

A worker in the API reads each started challenge once a minute from Statistics
(`POST /api/statistics/challenge-scores`) with the Keycloak service client `velotime.challenges.api`. When a reading fails,
the last standing stays and `standingsProblem` says why: `statistics_unavailable`, `facilities_unavailable`,
`laps_need_correction` (laps without a valid distance, as on the leaderboards) or `no_facilities` (at all facilities, but
none has counted). Distances are kept in whole millimetres, so equal rides tie and reach the same goals.

The result becomes final with the first reading made after `settlesAt`, or after an admin asked to finish, unless the
challenge is held or Statistics still has corrections queued. The frozen result, the trophies and the state are saved in one
transaction. Nothing changes them afterwards.

## Riders and privacy

Riders are ids; names are read from Statistics when shown, and a problem there is a 503. A private rider who joined is counted
in `privateRiderCount`, has no rank and can earn a goal trophy, whose `riderId` and `riderName` are null here. A rider who
goes private after the end leaves the final list and keeps the trophies.

A private rider counts in their team's score. Members and admins see them without a name or score.

## Trophies

At most one per rider and kind: `Goal` (the highest level reached) when the challenge has goals, and `Placement` (ranks 1 to
3) when `placementTrophies` is on. Equal scores share a rank, so there can be two in first place and none in second.
`TeamPlacement` is the same for the first three teams: every member whose score counted gets one, with the team's score and
name. `TeamGoal` is the highest of the teams' goals the team reached, for the same members. Each
row holds a copy of the names, places, period, metric, score, rank and goal.

The worker sends each winner one notice per challenge (`PUT /api/system/notifications/{id}`, permission
`notifications.send`), whose id is the lowest of the rider's trophy ids there, so a repeat changes nothing. It is tried again
every five minutes and given up after seven days. A trophy withdrawn before the notice is sent is not mentioned.
