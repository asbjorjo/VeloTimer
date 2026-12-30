# Documentation

Start with the [README](../README.md) for an overview. API contracts are in [api/](../api), and classes and endpoints on the
[reference site](https://asbjorjo.github.io/VeloTimer/).

## Guides

How each part works today.

| Guide | Covers |
| --- | --- |
| [Development guide](guides/development.md) | Run and test VeloTime on your own machine |
| [WebUI](guides/webui.md) | The web app, its backend for frontend, output caching and display preferences |
| [Statistics](guides/statistics.md) | Public results and Hall of Fame |
| [Info screens](guides/info-screens.md) | Facility info screens |
| [Challenges](guides/challenges.md) | Challenges over a period, their results and trophies |
| [Session export](guides/session-export.md) | FIT and TCX downloads, and export to Strava |
| [Administration](guides/administration.md) | Administration pages, facility subscriptions and transponder status |
| [Access control](guides/access-control.md) | Roles, grants, coaches and access tokens |
| [Timing agents](guides/agents.md) | Agent messaging, control commands, enrollment and configuration |
| [Transponder Ownership Events](guides/transponder-ownership.md) | Ownership events and how results are linked to riders |
| [Backend cache consistency](guides/caching.md) | How services cache data and keep replicas in step |
| [Message bus topology deployment](guides/message-bus-topology.md) | Service Bus topics, subscriptions and filters |
| [Deployment](guides/deployment.md) | Schema migrations, maintenance releases and log levels |
| [Publishing](guides/releasing.md) | Development, stable and hotfix releases, and the code reference site |

## Runbooks and setup

- [Build apps on live lap times](app-developer-guide.md)
- [Connect, re-install or cut off a timing agent](agent-onboarding.md)
- [Statistics recomputes, replays and signals](statistics-operations-runbook.md)
- [Timing loop health](timing-loop-health-runbook.md)
- [Notifications platform and deployment](notifications-platform.md)
- [Set up the release bot](release-bot-setup.md)
- [Transponder battery warnings](transponder-battery-warning.md)

## Design records

Plans record why a feature was built the way it was. They can be older than the code; research notes are in
[research/](research).

- [Fine-grained access control](access-control-plan.md)
- [Plan: agent onboarding](agent-onboarding-plan.md)
- [Agent registry access](agent-registry-access-plan.md)
- [Plan: remote configuration for timing agents](agent-remote-configuration-plan.md)
- [Atmospheric conditions and air density](atmospheric-conditions-plan.md)
- [Azure access without stored secrets (Keycloak-brokered identity)](azure-workload-identity-plan.md)
- [Challenges, teams and trophies](challenges-plan.md)
- [CI and release pipeline plan](ci-plan.md)
- [Cookie consent plan](cookie-consent-plan.md)
- [Derny-paced times](derny-paced-plan.md)
- [Facility admin overview](facility-admin-overview-plan.md)
- [Facility subscriptions (manual)](facility-subscription-plan.md)
- [Garmin Connect: merged Strava upload](garmin-connect-plan.md)
- [Hall of Fame implementation plan](hall-of-fame-plan.md)
- [Facility info screens](info-screens-plan.md)
- [Plan: migrate legacy (v1) statistics by replaying v1 passings](legacy-statistics-migration-plan.md)
- [Periods left off leaderboards](leaderboard-exclusions-plan.md)
- [Live rider lap times](live-rider-feed-plan.md)
- [Plan: loop status history and loop health graphs for admins](loop-health-plan.md)
- [VeloTime MCP server](mcp-server-plan.md)
- [Multi-sport support per facility](multi-sport-plan.md)
- [Plan: notifications rewrite for a smoother reader experience](notifications-plan.md)
- [Plan: deterministic UUIDv5 passing ID helper for agents (issue #141)](passing-id-helper-plan.md)
- [Plan: passing replays from the source system, with per-agent capabilities](passing-replay-plan.md)
- [Power data analysis and CdA](power-analysis-plan.md)
- [Plan: production cluster, zero-downtime upgrades, and a replay lane](production-cluster-plan.md)
- [Race day pace](race-pace-plan.md)
- [Gendered and age-grouped rankings](ranking-groups-plan.md)
- [Replay-safe, order-independent statistics: refactoring plan](replay-safe-statistics-plan.md)
- [Rider pages under /me](rider-overview-plan.md)
- [Rider sessions plan](rider-sessions-plan.md)
- [Session export (Strava, other services, files)](session-export-plan.md)
- [Sprint breakdown (200 m training analysis)](sprint-breakdown-plan.md)
- [Required intermediate course points for statistics](statistics-required-points-plan.md)
- [Statistics approval-limit editor](statistics-thresholds-ui.md)
- [Statistics validity-threshold messaging rollout](statistics-validity-thresholds-messaging.md)
- [Statistics item validity thresholds](statistics-validity-thresholds-plan.md)
- [Team pursuit pacing](team-pursuit-plan.md)
- [Time-bound timing-point/coursepoint associations](time-bound-timing-associations-plan.md)
- [Track layouts on a map](track-map-plan.md)
