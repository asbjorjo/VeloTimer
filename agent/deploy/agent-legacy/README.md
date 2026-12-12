# Standalone legacy agent

Runs the VeloTimer v1 migration agent (`agent/src/Agent.Legacy`, installation `velotimer-v1`) outside the cluster with
its own PostgreSQL for the agent store, so a long replay does not share a database with the v2 services. What the
agent does and how to start a replay is in
[the migration plan](../../../docs/legacy-statistics-migration-plan.md#running-the-migration).

## Start

1. Stop the cluster agent. Two agents with the same ID would share one control subscription and fight over
   replay commands. In velotime-infra, set `velotime-agent-legacy.enabled: false` in
   `clusters/development/applications/velotime-migration/helmrelease-patch.yaml`, or scale the deployment to 0.
   Let a running replay finish, or cancel it, before you stop it: replay progress and unsent outbox messages
   live in the agent store, and the new store starts empty.
2. `cp .env.example .env` and fill in `ENROLLMENT_CODE` and `AGENT_DB_PASSWORD`. Pick an `AGENT_TAG`: an agent
   release (an `agent-v*` tag, see [the agent release train](../../README.md)) newer than `2.9.0-alpha.1`, the
   first with only the agent ID and code local; compose refuses to start without a tag. Issue the
   code in **Admin > Timing installations > velotimer-v1 > Agent access** (not "In-cluster agent": the code carries
   the public API address). It works once and for 48 hours, and using it replaces the cluster agent's credential, so
   the cluster agent needs a new code when it comes back.
3. Set the v1 database (a secret), track, cut-over and any replay tuning on the installation's **Configuration** tab.
   The settings are kept per installation, so they carry over from the cluster agent. Until a version is saved the
   agent starts, enrolls and waits.
4. `docker login ghcr.io` with a token that can read `asbjorjo/velotime-agent-legacy`.
5. `docker compose up -d`, then `docker compose logs -f agent-legacy`.

On start the agent applies its store migrations, sends the v1 loops as the installation layout and advertises the
`Source` replay. Start replays from **Admin > Installations > velotimer-v1 > Passing replays**. Re-running a range
is safe: passing IDs are deterministic, so Timing counts repeats as duplicates.

## Stop and clean up

`docker compose down` keeps the store volume (replay checkpoints survive a restart). `docker compose down -v`
deletes it; do that only when no replay is running and the outbox is empty.

## Throughput

A separate store removes contention with the v2 services, but it is not the main limit. The agent's outbox sends one
message per round trip to Azure Service Bus (`PollBatchSize = 1`, kept so a failed message cannot let later ones
overtake it), and the Timing processor handles one agent's passings in order. So the latency between this host and
Service Bus sets the pace: run it close to the Service Bus region if you can. The replay chunk size and pause
(Configuration tab, Advanced) only change how far the replay reads ahead of the outbox.
