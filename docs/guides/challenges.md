# Challenges

Riders compete in laps, distance, active days or a best time over a period, at one facility, several, or all of them. When
the result is final, riders who reached a goal or a top three place get a trophy that is never recalculated. Challenges are
run at Admin → Challenges; the [contract](../../api/challenges-contract.md) has the rules and the
[plan](../challenges-plan.md) the reasons. Pages for riders, info screens and teams are later phases of the plan.

## Who runs them

`challenges.manage`, part of the facility admin role: challenges that count only the admin's own facilities. Challenges at
all facilities, and withdrawing a trophy, need a platform admin.

`/admin/challenges` lists the challenges by period, filtered by facility and text. `/admin/challenges/{id}` has the settings,
the standings, the trophies and the history, and the steps under Actions: hold or release the result, make it final early,
cancel, copy, archive. A challenge starts as a draft and counts nobody until it is published. Once it has started, only its
texts and the hours until the result is final can be changed. New challenges count everyone with public statistics; signing
up comes with the riders' pages (the API already takes both). WebAssembly reaches the API through the BFF routes under
`/api/admin/challenges`.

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
2. The Keycloak service client `velotime.challenges.api` with realm role `challenges-api` (permission
   `statistics.scores.read`) and Full scope allowed, like the other service clients. Its secret is `CLIENT_SECRET` on the
   Challenges API (`module-challenges-api.secrets.clientSecret` or the existing Secret), or `keycloakIdentity` with a
   federated client.
3. Release order: Access and Statistics APIs before the Challenges API, then the WebUI. A chart upgrade does this well
   enough: until Statistics knows the read, challenges show "Statistics unavailable" and catch up a minute later.
