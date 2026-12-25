# Deployment

Running the `velotime` Helm chart. Service Bus entities have [their own guide](message-bus-topology.md), and the
chart's values are described in [charts/velotime](../../charts/velotime/README.md).

## Helm schema migrations

Install or upgrade the **application `velotime` chart** to run Facilities,
Statistics, Timing, Profiles, Notifications, Displays, and Access schema migrations as release-scoped Kubernetes
Jobs. These Jobs have `pre-install,pre-upgrade` hooks in the same release as the
application Deployments. Helm waits for each Job to complete before applying the
ordinary release resources, even without `--wait`. A failed Job or hook timeout
fails the operation before the Deployment updates. Application pods no longer
run migration init containers on restart or scale-out.

The seven Jobs run sequentially in Facilities, Statistics, Timing, Profiles,
Notifications, Displays, Access order.
All currently use `ConnectionStrings__velotimedb` and their service-owned schemas.
This hook ordering does not coordinate separate releases, external migration
runners, or concurrent database clients. Module subcharts are implementation
details of the application chart; deploy the application chart to obtain its
migration gate.

### Configuration and credentials

For each domain, `migrationJobs.domains.<domain>` can override:

- `enabled`: explicit true/false takes precedence over consumer settings.
  Otherwise a Job runs if any API/processor consumer has `migration.enabled: true`.
  Statistics and Timing each get one Job, not separate API/processor Jobs.
- `existingSecret`: a pre-provisioned Secret containing
  `ConnectionStrings__velotimedb`. By default this is the API's `existingSecret`.
  Set it to `""` to render a migration-only Secret from database values.
- `database`: partial overrides of the API's `database` values, including optional
  `name` (default `velotimedb`). Only used when no existing Secret is selected.
- `image.pullPolicy`: defaults to the API's `migration.image.pullPolicy`.

**API configuration is authoritative by default, even if only the processor
requests migration.** If the API and processor target different databases, choose
the intended migration target explicitly; the chart cannot inspect externally
managed Secret contents or migrate multiple targets from a single domain Job.
Global image repository/tag and image-pull Secrets apply to migration Jobs too.
OIDC configuration follows the API/global values, using a migration-only ConfigMap.

For example, separate a migration identity from runtime access:

```yaml
module-profiles-api:
  existingSecret: profiles-runtime
migrationJobs:
  backoffLimit: 1
  activeDeadlineSeconds: 600
  domains:
    profiles:
      existingSecret: profiles-schema-migration
```

Both external Secrets must already exist. All four APIs also support
chart-managed credentials through their existing `database` settings and an empty
`existingSecret`. Ordinary application Secrets retain normal Helm ownership.
Migration-only Secrets contain only the database connection string and are
created before the Jobs using the current operation's values, not the old
release's configuration.

The database, network access, image-pull credentials, and external Secrets must
be available **before** install/upgrade starts. A pre-install Job cannot use
ordinary resources that this same release has not created yet. Do not disable
hooks (`--no-hooks`) when depending on this migration gate. If a deployment
controller merely renders chart YAML, verify its own hook execution/ordering
semantics; annotations alone do not enforce the Helm lifecycle.

### Timeouts, diagnostics, and cleanup

`migrationJobs.backoffLimit` defaults to `1` (zero is supported);
`migrationJobs.activeDeadlineSeconds` defaults to `600` per Job. Size Helm's
`--timeout` to accommodate the expected hook duration and the chosen Job
deadlines/retries; it must not expire before an otherwise healthy migration
completes. Migration executables exit nonzero on failure, including interrupted
migrations. Retries must tolerate migrations that were already partially or
fully applied; execution is not an exactly-once guarantee.

Successful hook Jobs are deleted. Failed Jobs remain for `kubectl logs` and
`kubectl describe` until the next invocation replaces them. Migration hook
Secrets/ConfigMaps use `before-hook-creation` only: they remain between runs and
are replaced before the next enabled hook execution. They must not use
`hook-succeeded`, which would delete them immediately after creation and before
the Jobs consume them.

Hook configuration is **not automatically removed by Helm uninstall**. After
uninstall, remove retained credential/configuration objects explicitly, scoped to
the namespace and release:

```bash
kubectl -n <namespace> delete secret,configmap \
  -l 'app.kubernetes.io/instance=<release>,velotime.io/migration-config=true'
```

If a domain is disabled or switched to an external Secret, its old hook
configuration can remain. After ensuring no migration Job is using it, use the
same selector with `,velotime.io/migration-domain=<domain>` to remove only that
domain's retained configuration. Cleanup never targets externally managed
Secrets. Account for this retained credential material in operational procedures.

### Bootstrap, upgrades, and rollback

Bootstrap (dev seed data) is part of the application chart and off by default.
With `bootstrap.enabled: true` it runs as a `pre-install,pre-upgrade` hook Job
(weight `10`) after all schema migration Jobs (weights `0`..`8`), so it needs no
migration init containers. It uses `bootstrap.existingSecret` (a Secret with
`ConnectionStrings__velotimedb` for a user that can write the Facilities,
Statistics, Timing and Displays schemas), or with an empty value a hook Secret
rendered from `bootstrap.database` merged over `module-facilities-api.database`.
`bootstrap.backoffLimit` and `bootstrap.activeDeadlineSeconds` default to `1` and
`600`. A failed bootstrap Job fails the operation like a failed migration.

Old application pods remain active during pre-upgrade migrations. Use
backward-compatible expand/contract schema changes and test the previous
application version against the new schema. Helm rollback/automatic rollback
reverts Kubernetes resources, **not database changes**, and hook side effects are
not transactional with the release. Rolling back to an older chart may restore
its per-pod init containers against the already-upgraded database.

## Maintenance releases

Every release must run against the schema and topology of the release after it (see
[the compatibility rule](../production-cluster-plan.md#compatibility-rule-for-migrations-and-topology)).
The `release-compat` check on pull requests into `develop` fails when a new migration drops or
renames a table, column or schema, makes a column `NOT NULL` (EF calls or raw SQL in
`Up()`), when `topology.json` removes or changes a subscription or rule, or when an API
contract in `api/specs` changes so that existing callers break
([oasdiff](https://github.com/oasdiff/oasdiff) compares them). The pull request then ticks one box under **Release compatibility**:

- **Contract step**: the release before already stopped using what this removes, so the
  old pods are safe.
- **Maintenance release**: the change breaks the running release and is shipped with
  downtime instead of two steps.

A maintenance release runs like this:

1. Announce it beforehand as a notice with the start time.
2. Say so in the infra promotion PR that moves the cluster to the release.
3. Suspend the release and scale the APIs, processors and WebUI to 0, for example
   `flux suspend helmrelease velotime -n velotime` and
   `kubectl -n velotime scale deployment --all --replicas=0`. Agents keep buffering in
   Service Bus, so no passings are lost.
4. Merge the promotion PR and `flux resume helmrelease velotime -n velotime`. The hooks
   migrate, then the Deployments come back at their configured replicas.
5. Check the readiness of every Deployment and that the processors drain their backlog.

Chart regression tests exercise rendered install/upgrade resources:

```bash
python3 -m pip install -r charts/tests/requirements.txt
python3 -m unittest discover -s charts/tests -v
```

Run the chart dependency updates from the `charts` job in [CI](../../.github/workflows/ci.yml)
first. These tests do not replace a disposable-cluster acceptance test: exercise a
fresh install, no-op/pending upgrade, failed migration, timeout, and retry; confirm
failed pre-upgrade hooks leave application Deployment image/spec updates unapplied.

## Log levels

Each service reads its levels from `Logging:LogLevel` in `appsettings.json`. A cluster overrides them for every
VeloTime container (APIs, processors, replay lanes, WebUI, migration, topology and bootstrap jobs) with
`global.logging.logLevel` in the `velotime` chart; each entry becomes a `Logging__LogLevel__<category>` env var,
which beats `appsettings.json`. Production keeps our own categories and quiets third-party libraries:

```yaml
global:
  logging:
    logLevel:
      Default: Warning
      Microsoft.Hosting.Lifetime: Warning   # appsettings.json sets this one to Information
      VeloTime: Information
```

The `VeloTime` prefix only covers loggers whose category starts with `VeloTime.`: `ILogger<T>` for types in a
`VeloTime.*` namespace, and named categories created as `CreateLogger("VeloTime.<Area>.<Name>")`. Name new
string categories that way, or production drops their information logs.

Agents run outside the cluster, so `ConfigureAgent()` sets their defaults in code: `Microsoft`, `System`, `Azure`,
`Npgsql`, `SlimMessageBus` and `Polly` log at Warning (EF Core would otherwise log every command, and agents save
on every passing), `Microsoft.Hosting.Lifetime` and `VeloTime` keep the configured default. These rules go before
the agent's own configuration, so `Logging:LogLevel:<category>` in its `appsettings.json` or a
`Logging__LogLevel__<category>` env var still wins, for example `Logging__LogLevel__Microsoft.EntityFrameworkCore=Information`
to see SQL again. See [AgentLogDefaults.cs](../../agent/src/Agent/Logging/AgentLogDefaults.cs).
