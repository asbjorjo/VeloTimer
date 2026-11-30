# CI workflow regression

`CiWorkflowTests` parses the copied `.github/workflows/ci.yml` fixture with test-only
YamlDotNet. It pins master/v2 push and pull-request triggers, existing PR filters,
draft handling and the test command, and the split into two jobs:

- `unit` runs for pushes to v2 and non-draft PRs into v2 (any base except master). It has
  no PostgreSQL service or connection variables, so the PostgreSQL-gated tests skip.
- `integration` runs for pushes to master, non-draft PRs into master and manual
  `workflow_dispatch` runs. It sets `VELOTIME_TEST_RELEASE_PUBLISH=true`, which enables
  `NotificationsPublishedAssetTests` (a Release WebUI publish that keeps the Platform tests
  waiting for over ten minutes). It starts the PostgreSQL 17 service, and the test checks that
  Facilities, outbox, statistics, notification, displays and access connections match the service's published
  port and ephemeral credentials.

After the test step, CI writes an overall and per-project pass/fail/skip summary,
including failed test names and the 15 slowest tests, to the GitHub Actions job summary
and the job log. The summary step runs
even when tests fail; the TRX result artifact upload remains available independently.

Run the focused check:

```sh
dotnet test src/VeloTime.Platform.Test/VeloTime.Platform.Test.csproj --filter FullyQualifiedName~CiWorkflowTests --logger "trx" /p:CollectCoverage=true /p:CoverletOutputFormat=lcov
actionlint .github/workflows/ci.yml
```

The integration job sets `VELOTIME_TEST_REQUIRE_POSTGRES=true`. With it, a missing/blank
`FACILITIES_TEST_POSTGRES_ADMIN_CONNECTION` (or notification, displays or access connection) fails the
platform, notification, displays and access guard tests instead of letting CI succeed with PostgreSQL tests
skipped. Local runs and the unit job retain the existing explicit PostgreSQL opt-in.

For integration validation, use a disposable `postgres:17-alpine` server with the
existing CI service's test-only password. Set `OIDC_AUDIENCE=https://build.invalid` and
`FACILITIES_TEST_POSTGRES_ADMIN_CONNECTION` to that server's host/published port,
`Database=postgres`, and administrator credentials. Never use an application database
or production credentials: the fixtures create, migrate and drop generated databases.

Run the existing test command with these focused project/filter pairs:

- `src/VeloTime.Module.Facilities.Test/VeloTime.Module.Facilities.Test.csproj`:
  `FullyQualifiedName~TimingAssociationPostgresTests|FullyQualifiedName~TimingAssociationOutboxTests`
- `src/Module.Facilities.Api.Test/VeloTime.Module.Facilities.Api.Test.csproj`:
  `FullyQualifiedName~TimingAssociationConfirmationTests|FullyQualifiedName~TimingAssociationEndpointTests|FullyQualifiedName~FacilitiesEndpointTests`

Both runs must report zero skipped tests. This covers migration/backfill, exclusions,
concurrent writers, confirmations, snapshot reads and outbox recovery/atomicity.
