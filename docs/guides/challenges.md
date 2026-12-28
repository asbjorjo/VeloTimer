# Challenges

Riders, alone or in teams, compete in laps, distance, active days or a best time over a period, at one facility, several, or all of them. When
the result is final, riders who reached a goal or a top three place get a trophy that is never recalculated. Challenges are
run at Admin → Challenges; the [contract](../../api/challenges-contract.md) has the rules and the
[plan](../challenges-plan.md) the reasons.

## Who runs them

`challenges.manage`, part of the facility admin role: challenges that count only the admin's own facilities. Challenges at
all facilities, and withdrawing a trophy, need a platform admin.

`/admin/challenges` lists the challenges by period, filtered by facility and text. `/admin/challenges/{id}` has the settings,
the standings, the trophies and the history, and the steps under Actions: hold or release the result, make it final early,
cancel, copy, archive. A challenge starts as a draft and counts nobody until it is published. Once it has started, only its
texts and the hours until the result is final can be changed. WebAssembly reaches the API through the BFF routes under
`/api/admin/challenges`.

"Who takes part" is a choice per challenge: riders who join (the standard), or everyone with public statistics who rides in
the period. A challenge over a period that has already ended can only be the second kind, since nobody could join it.

## Teams

Turn on **Teams compete** in a challenge that riders join, and choose:

- **Team score**: the total of all members suits teams of the same size. The sum of the best members suits uneven teams. For
  a best time it is the average of the fastest members, and a team with fewer times is not ranked.
- **Most members on a team**, and whether riders are ranked as well.
- **Team goals**: up to three, measured on the team's score. They come besides the goals for each rider.

Publish it before the start: riders make their own teams until then. The one who makes a team is its captain and shares an
invite link, which works for anyone signed in. The teams are locked when the challenge starts. After that only an admin can
change them, under the challenge's Teams tab, until the result is final. A rider who is moved takes their whole score along.

Team names are free text that shows on the website and on open screens. Rename or remove an unsuitable one under Teams; a
name can be changed even after the final result, but trophies keep the name the team had then.

Every member whose score counted for one of the first three teams gets the team's trophy, and so does every member whose
score counted when the team reached a goal, for the hardest one. Riders with private statistics count for their team without
being named.

To run a challenge again with the same teams, choose **Copy with the teams** under Actions. The new draft has the teams by
name, without riders: nobody takes part without joining. A rider who was on a team is back on it when they join before the
start, as long as it has room, and the first one back is its captain. Rename or remove teams in the draft as needed. A team
nobody came back to is not listed once the challenge has started. The ordinary copy has the team settings and no teams.

## What riders see

Signed-in riders find challenges under Results → Challenges; signed-out visitors are asked to sign in.

- `/challenges` lists those the rider takes part in, the open and coming ones, and the finished ones. Drafts, cancelled and
  archived challenges are left out, and so is one at chosen facilities when none of them has an active Website
  subscription.
- `/challenges/{id}` has the rules, the rider's own score, place and distance to the next place and goal, and the ranking,
  which becomes the final result. A cancelled or archived challenge still opens from its address.
  In a challenge with teams it also has the rider's team and the ranking of teams.
- `/challenges/{id}/join/{token}` is where a team's invite link leads. It shows the team before the rider joins it.
- `/me` shows the challenges under way and the latest trophies, and `/me/trophies` all of them. Trophies stay when a
  challenge is archived or a subscription ends. A coach sees both on the rider's overview under `/coach`.

A rider can join until the challenge ends, and everything ridden in its period counts, also before joining. Leaving is
possible until the result is final and takes the rider out of the standings at once. A rider with private statistics who
joins follows their own progress and can win goal trophies, but has no place and is not named in the ranking.

Trophy winners get one notice per challenge, usually within a minute of the final result. If the
Notifications API does not answer, the notice is tried again every five minutes for a week; the trophy is there regardless.

## On info screens

Add a panel of the type Challenge to a screen under Admin → Info screens and pick the challenge. The list has the published
challenges that count the screen's facility. The panel shows the ranking or the progress to the goals, and the winners when
it is over. In a challenge with teams it can rank the teams instead of the riders, and then shows the goals of
the teams. Screens are open without signing in, by the screen's own access rule, so the names of riders with public
statistics are visible there. See [info screens](info-screens.md).

## What happens by itself

The Challenges API (`module-challenges-api`) reads the scores of every started challenge from Statistics about once a minute
and stores them, so pages add no load on Statistics. Forty-eight hours after the end (adjustable per challenge) it saves the
final result and gives the trophies. Several replicas share the work; each challenge is refreshed by one of them.

A result that does not become final has its reason on the challenge's page:

| Shown | Meaning | What to do |
| --- | --- | --- |
| On hold | An admin put the result on hold | Take the result off hold |
| Corrections are still being worked through | Statistics is recomputing results for these facilities and this period | Wait; see the [recompute runbook](../statistics-operations-runbook.md) if it does not end |
| Some laps have no valid distance | A lap has no valid distance, which also stops the lap leaderboards | Correct the facility's layout or the statistics configuration, then recompute |
| No facility counts now | A challenge at all facilities has found none with an active Website subscription | Check the facilities' subscriptions. The result does not become final until one counts |
| The statistics or facilities could not be read | The service did not answer | The standing is kept and the read repeated every minute |

Races and derny sessions the loops missed should be added under
[Times left off leaderboards](administration.md#times-left-off-leaderboards) before the result is final: those times then
do not count for a best time. Their laps, distance and active days still count.

After the result is final, recomputes, replays and changed ownership do not touch it. If a trophy was given wrongly, a
platform admin withdraws it with a reason, which only platform admins can read.

## Deployment

1. The Challenges migration creates the schema `challenges` (`ef.__ef_migrations_history` as usual). The database user needs
   the same rights there as in the other module schemas.
2. The Keycloak service client `velotime.challenges.api` with realm role `challenges-api` (permissions
   `statistics.scores.read` and `notifications.send`) and Full scope allowed, like the other service clients. Its secret
   is `CLIENT_SECRET` on the Challenges API (`module-challenges-api.secrets.clientSecret` or the existing Secret), or
   `keycloakIdentity` with a federated client.
3. Release order: Access and Statistics APIs before the Challenges API, then the WebUI. A chart upgrade does this well
   enough: until Statistics knows the read, challenges show "Statistics unavailable" and catch up a minute later.
