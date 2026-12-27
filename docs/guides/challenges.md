# Challenges

Riders compete in laps, distance, active days or a best time over a period, at one facility, several, or all of them. When
the result is final, riders who reached a goal or a top three place get a trophy that is never recalculated. Challenges are
run at Admin → Challenges; the [contract](../../api/challenges-contract.md) has the rules and the
[plan](../challenges-plan.md) the reasons. Pages for riders, info screens and teams are later phases of the plan.

## Who runs them

`challenges.manage`, part of the facility admin role: challenges that count only the admin's own facilities. Challenges at
all facilities, and withdrawing a trophy, need a platform admin.

## What happens by itself

The Challenges API (`module-challenges-api`) reads the scores of every started challenge from Statistics about once a minute
and stores them, so pages add no load on Statistics. Forty-eight hours after the end (adjustable per challenge) it saves the
final result and gives the trophies. Several replicas share the work; each challenge is refreshed by one of them.

A result that does not become final has its reason on the challenge's page:

| Shown | Meaning | What to do |
| --- | --- | --- |
| Held | An admin pressed Hold | Release it |
| Corrections are queued | Statistics is recomputing results for these facilities and this period | Wait; see the [recompute runbook](../statistics-operations-runbook.md) if it does not end |
| Laps need correcting | A lap has no valid distance, which also stops the lap leaderboards | Correct the facility's layout or the statistics configuration, then recompute |
| Statistics or Facilities unavailable | The service did not answer | The standing is kept and the read repeated every minute |

After the result is final, recomputes, replays and changed ownership do not touch it. If a trophy was given wrongly, a
platform admin withdraws it with a reason.

## Deployment

1. The Challenges migration creates the schema `challenges` (`ef.__ef_migrations_history` as usual). The database user needs
   the same rights there as in the other module schemas.
2. The Keycloak service client `velotime.challenges.api` with realm role `challenges-api` (permission
   `statistics.scores.read`) and Full scope allowed, like the other service clients. Its secret is `CLIENT_SECRET` on the
   Challenges API (`module-challenges-api.secrets.clientSecret` or the existing Secret), or `keycloakIdentity` with a
   federated client.
3. Release order: Access and Statistics APIs before the Challenges API, then the WebUI. A chart upgrade does this well
   enough: until Statistics knows the read, challenges show "Statistics unavailable" and catch up a minute later.
