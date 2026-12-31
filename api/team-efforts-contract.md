# Team efforts API contract

What the riders of a [riding team](access-contract.md#riding-teams) rode together, and how they paced it
(plan: [docs/team-pursuit-plan.md](../docs/team-pursuit-plan.md)). Owner: Module.Statistics. Times are UTC, quantities SI, durations
in seconds. Responses are `no-store` and worked out on every read; only the targets, names and notes are stored.

## Access

Anyone in the team, rider or coach. Statistics asks Access for the team with the caller's own token on every read, so leaving a team
closes it at once. Everyone else gets 404, as for a team that does not exist. 503 when Access can't be reached. Personal access
tokens are not accepted.

A rider's times count from the start of the day they joined, in the time zone of the facility, and never from before
`sharesAfter`. Times after a transponder changed owner are not theirs. Riders are user ids; the names are in the team.

What leaves here is only what the team's riders rode in a line. A rider who left it is followed for one more lap, and shown again at the
finish when they still ride within half a lap, because they may decide the time. A teammate who is only
passed is not shown: whoever joins later has to stay in the line for 500 m. A rider who does not share yet, and anyone
outside the team, shows as `othersInLine` and nothing more.

## Finding efforts

`GET /api/statistics/teams/{teamId}/efforts?from&to` (`ListTeamEfforts`), at most 31 days.

- Two riders are together when they cross the same loop at most 1 s after the rider ahead. The first and last of the line can be
  further apart. A stretch is at least 1,000 m of that, in track cycling. Missed readings do not end it.
- Each stretch gives one effort: the fastest 4,000 m in it, or 3,000, 2,000 or 1,000 m when it is shorter. A start with a loop half
  a lap away is preferred, because only it gives half laps. On a track whose loops never lie that far apart, it is the nearest whole
  number of laps, so `distanceMetres` can be 3,900.
- `metres` (4000, 3000, 2000 or 1000) asks for the fastest over that distance in each stretch instead, for a trend. Shorter stretches are left out.
- `TeamEffortsDTO`: the fastest average speed first, at most 100, and `more` when there were others. Facilities without the Website
  subscription are left out.

## One effort

`GET /api/statistics/teams/{teamId}/efforts/detail?start&metres` (`GetTeamEffort`)

`start` and `metres` (4000, 3000, 2000 or 1000) are those of the effort. The nearest start in the stretch is used. Without `metres` it is
the whole stretch around `start`. 404 when nothing was ridden together then, 402 at a facility without the Website subscription.

- `seconds`: first rider over the start to `timedRider` over the finish. That is the third, as in the rules, or the second for a pair and for a
  team that is down to two. Null when a loop missed somebody who may decide it.
- `marks`: the front of the team at every half lap (`halfLaps`) or lap, whoever it is. A new leader was a wheel behind, so a change adds that
  gap (about 0.15 s) to the lap and half lap it is in, also at the same speed. Null where
  the loop may have missed the leader. A leader who gets more than 1 s clear is still the front, with the gap on the second rider, for a
  lap or until they are back in the line. The lap where such a leader is gone has no time.
- `turns`: a rider leads from the first loop where they are in front and still ahead of the old leader the next time both are read. One missed
  reading is never a change; it can move one to the next loop. `lapSeconds` and `changeSeconds` are
  without the gap of the rider taking over, read at the loop before, so an even speed gives even laps and changes of zero. `changeSeconds` is the
  half lap of the change against the mean of its neighbours, `backOnSeconds` the time from the last loop in front to being last in the line.
- `riders`: share of the distance in front, average lap there, average gap in the line, and `leftAtMetres` when they were more than 1 s behind
  until the end, for at least half a lap.
- `passes`: the line at every loop. `state` is `InLine`, `Off` (left the line at most a lap ago, or at the finish), `NotTimed` (missed by the loop) or `Away`.
- `standing`: the first lap was at least 15 % slower than the median one. The clock starts at the first loop, so the time before it is not in.
- `othersInLine`: a transponder outside the team was in the line or within 1 s ahead of it at three loops or more, so the front may not be the
  team's.
- `derny`: a derny was on the track, read by the loops or entered by an admin.
- `choices`, `earlier` and `later`: what to ask for to see another distance or a start one lap away.

## Live

`GET /api/statistics/teams/{teamId}/live?metres&start` (`StreamTeamLive`), Server-Sent Events, for a coach at the track

- `team` events carry a `TeamLiveDTO` that replaces the one before, sent first and then whenever it changed. `heartbeat` is empty.
- Same access and limits on what is shared as above. Access is asked again every 30 seconds. The stream ends when the caller is out of the team,
  their token ran out, the riders or what they share changed, or Access has been away for five minutes. Then reconnect; a 404 is final. 429 when the
  caller has too many live streams open.
- An effort shows from 500 m in a line, and for 30 minutes after its last reading. `efforts` has each rider's latest one, so two groups
  are two efforts, also when one is done. Those last read within 60 seconds of the newest come first, the largest of them on top.
- `metres` (default 4000) is the distance to ride, `distanceMetres` what the loops allow and `riddenMetres` how far the front has come.
- Without `start` it counts from where the line began. With it, from the loop nearest in time; `earlier` and `later` are the loops beside it, and
  `rolling` says that they were in a line before the start. A start more than 30 seconds after the last reading waits for the next time they ride in a line.
- `seconds` is the team time once `finished`. It is null until the deciding rider is read, and stays null when a loop missed the finish or them.
- `marks`, `turns` and `line` are as in one effort. In `line`, a rider the latest loop has not read yet is `NotTimed`, until a later loop tells that they left.
- Nothing is sent from a facility without the Website subscription. `liveTimingOffFacilityId` is where the team rides now while live timing is switched off.
- No power (`watts` on the turns is null), derny, `othersInLine`, name or note: one effort has them afterwards.

## Power

`power` in `GetTeamEffort` and `watts` on its `turns`, from the riders' own [device recordings](device-recording-contract.md)

- Only riders who turned on `sharesPower` for this team ([riding teams](access-contract.md#riding-teams)), and always the caller's own.
  `shared` is false for the caller's own power that the team does not see. Turning it off or leaving closes it at once, as it is read with
  the team. It covers every effort the rider shares, also earlier ones.
- Whole-watt averages over the effort only: `watts` for the time in the line, `frontWatts`, `lineWatts` (behind somebody), `places` (2 is right
  behind the leader) and `watts` for each turn. No heart rate, cadence, second-by-second values, weight or drag area.
- A piece is what the rider rode from one loop to the next, on their own times. It counts for a place only when they had it at both loops,
  so the piece in which they took the front or left it counts for `watts` alone. A move between two places behind the leader still counts for `lineWatts`. Under 5 s, or with power for less than 90 % of a piece, there is no figure.
- The recording is lined up with the loops as on the session page. `clockMatched` is false when it has no usable speed: then the device's own clock
  is used, and the watts can be a few seconds out of place.
- The list of efforts, the comparison and the CSV do not carry power.

## Names and notes

`PUT /api/statistics/teams/{teamId}/efforts/note?start&metres` (`SaveTeamEffortNote`), with `start` and `metres` as for one effort

- A name of one line (80 characters) and a note (1,000 characters) for the stretch the effort is in, so every distance in it has the same. They
  come with `GetTeamEffort`, and the name with `ListTeamEfforts`. Both empty removes them.
- Anyone in the team, coaches included, can change them. The last change counts.
- They are kept by the time halfway through the stretch and who rode it, so they stay on the right ride after a recompute, and two groups riding at
  the same time have their own. When a rider goes from one group to another, they belong to the ride that shares most riders with them.
- They go when the statistics profile of the person who last saved them is deleted, or the last one of those who rode. They stay for the rest of
  the team when the writer or a rider leaves it. They stay when the team is deleted, and nobody can read them then.
- 402, 404 and 503 as for one effort.

## Targets

`GET /api/statistics/teams/{teamId}/targets` (`ListTeamTargets`), `PUT` and `DELETE …/targets/{metres}` (`SaveTeamTarget`, `DeleteTeamTarget`)

- One team time for each distance (4000, 3000, 2000 and 1000 m), and an opening lap for a standing start (`openingLapSeconds`, null when every lap
  is to be the same). It is the same for all the team's efforts, earlier ones too.
- Anyone in the team, coaches included, can change it. The last change counts.
- 400 for another distance, an average outside 5.5 to 25 m/s, or an opening lap under 5 s or over half of the time.
- The efforts do not carry the target; the WebUI spreads it over the laps.
- A target holds no personal data. It stays when the team is deleted, and nobody can read it then.
