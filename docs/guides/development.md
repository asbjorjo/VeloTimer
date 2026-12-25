# Development guide

How to run and test VeloTime on your own machine. The [README](../../README.md#getting-started) has the prerequisites, and
[AGENTS.md](../../AGENTS.md) the architecture and conventions.

## Run the system

The Aspire AppHost starts PostgreSQL, Redis, Keycloak, the APIs, the processors and the web app, applies the database
migrations and adds seed data. Docker must be running.

There is no local emulator for the message bus, so you need an
[Azure Service Bus](https://learn.microsoft.com/azure/service-bus-messaging/service-bus-messaging-overview) namespace of
your own, on the Standard tier or higher (topics are not in Basic). Store its connection strings as user secrets:

```shell
dotnet user-secrets set --project src/AppHost ConnectionStrings:MessageBus '<connection string>'
dotnet user-secrets set --project src/AppHost ConnectionStrings:MessageBusManagement '<connection string with Manage rights>'
```

The second one is optional: with it, the AppHost creates the topics and subscriptions on startup; without it, they must
already exist. See [message bus topology](message-bus-topology.md#local-development).

```shell
unset OIDC_AUDIENCE   # the build value is not meant for running
dotnet run --project src/AppHost
```

- The console prints the address of the Aspire dashboard, which links to the web app (`frontend`) and shows the logs.
- The processors don't start by themselves. Start them from the dashboard when you need passings to be processed.
- The development realm has a rider, `testuser`, and an administrator, `testadm`; their passwords are in the
  [realm import](../../config/keycloak/realms/velotime-realm.json).
- The other AppHost settings have development defaults in
  [appsettings.Development.json](../../src/AppHost/appsettings.Development.json).
- [Agent.Dummy](../../agent/README.md) simulates a timing agent.

## Run the tests

Builds and tests need `OIDC_AUDIENCE=https://build.invalid`, because building an API starts it to generate its OpenAPI
document ([why](access-control.md#access-token-audience-configuration)).

Tests that need PostgreSQL or Redis are skipped when no server is configured. This script starts disposable containers
and runs the tests as CI does:

```shell
.claude/skills/run-tests-locally/scripts/test-with-postgres.sh VeloTimer.sln
.claude/skills/run-tests-locally/scripts/test-with-postgres.sh src/Module.Statistics.Api.Test   # one project
.claude/skills/run-tests-locally/scripts/test-with-postgres.sh --stop                           # remove the containers
```

[AGENTS.md](../../AGENTS.md#local-validation) lists the other checks, such as the JavaScript and chart tests.
