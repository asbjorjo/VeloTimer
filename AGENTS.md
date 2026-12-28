# VeloTimer Agent Instructions

## Project Overview

VeloTimer is a competitive cycling race timing system built as .NET 10 microservices orchestrated with Aspire. It has ten domain services (Timing, Facilities, Statistics, Profiles, Notifications, Displays, Access, Export, Conditions, Challenges), shared infrastructure for hardware timing agents, a Blazor web frontend with a backend-for-frontend, and event-driven processors.

**Key Technologies:**

- `.NET 10` (all projects)
- **Aspire** for microservices orchestration
- **Entity Framework Core** with PostgreSQL
- **Blazor Server** for UI (with MudBlazor components)
- **SlimMessageBus** over **Azure Service Bus** for async messaging, with a PostgreSQL outbox
- **OpenAPI** specifications in `api/specs` as the API contracts, with **NSwag** clients generated from them
- **Keycloak** for authentication (OIDC)
- **OpenTelemetry** for observability
- **Helm** charts for Kubernetes deployment

## Working In The Repository

- Build and test baseline: `dotnet test --logger "trx" /p:CollectCoverage=true /p:CoverletOutputFormat=lcov` and `dotnet build --configuration Release`. [CI](.github/workflows/ci.yml) runs version checks, unit tests and chart checks on every pull request, and the PostgreSQL/Valkey integration suite on ready PRs into `develop` and `master`; `ci-ok` is the required check. See [docs/ci-plan.md](docs/ci-plan.md) and the [publish workflow](.github/workflows/publish.yml).
- Test projects: `src/VeloTime.Module.Timing.Test/`, `src/VeloTime.Module.Facilities.Test/`, `src/VeloTime.Module.Statistics.Test/`, `src/Module.Timing.Api.Test/`, `src/Module.Facilities.Api.Test/`, `src/Module.Statistics.Api.Test/`, `src/Module.Profiles.Api.Test/`, `src/Module.Notifications.Api.Test/`, `src/Module.Displays.Api.Test/`, `src/Module.Access.Api.Test/`, `src/Module.Conditions.Api.Test/`, `src/Module.Challenges.Api.Test/`, `src/Mcp.Test/`, `src/WebUI.Publish.Test/` (the release-publish CI job), `src/VeloTime.Platform.Test/`, and `src/VeloTime.Workers.Test/`. Start with targeted checks; use [TransponderTest.cs](src/VeloTime.Module.Timing.Test/TransponderTest.cs) for a domain-test example. The JavaScript tests are `node --test src/VeloTime.Platform.Test/RegistrationDates.test.mjs src/VeloTime.Platform.Test/DisplayScreen.test.mjs src/VeloTime.Platform.Test/DisplayTrack.test.mjs src/VeloTime.Platform.Test/TrackMapLive.test.mjs src/VeloTime.Platform.Test/BootResources.test.mjs`. CI test runs need `OIDC_AUDIENCE=https://build.invalid`; PostgreSQL is required for tests that exercise database integration.
- For concrete implementations, follow [TimingEndpoints.cs](src/Module.Timing.Api/Endpoints/TimingEndpoints.cs) for route grouping, [TransponderEndpoints.cs](src/Module.Timing.Api/Endpoints/TransponderEndpoints.cs) for typed results, [PassingObservedHandler.cs](src/Module.Timing.Processor/Handlers/PassingObservedHandler.cs) for message consumers, [InstallationMapper.cs](src/Module.Timing/Mapping/InstallationMapper.cs) for entity-to-contract mapping, and [Module.Timing/HostingExtensions.cs](src/Module.Timing/HostingExtensions.cs) for module registration.
- Package versions are centrally managed in [Directory.Packages.props](Directory.Packages.props); avoid adding per-project versions unless a project has an established exception.
- Design and contract records live in [api/](api/) (`specs/*.yaml` are the OpenAPI specifications, `*-contract.md` the notes around them), [docs/](docs/) (`*-plan.md`), and [docs/research/](docs/research/). Read the relevant record before changing a feature it covers, and update it in the same change when behavior or contracts move.
- [docs/README.md](docs/README.md) indexes the guides, runbooks and design records; [docs/guides/](docs/guides/) is the operations reference. Read the relevant guide rather than guessing: [WebUI BFF](docs/guides/webui.md#webui-backend-for-frontend), [agent messaging and outage recovery](docs/guides/agents.md#agent-messaging-and-outage-recovery), [access-token audience](docs/guides/access-control.md#access-token-audience-configuration), [Helm schema migrations](docs/guides/deployment.md#helm-schema-migrations), [message bus topology](docs/guides/message-bus-topology.md), [backend cache consistency](docs/guides/caching.md), [access control](docs/guides/access-control.md), and [publishing](docs/guides/releasing.md). Keep operations and feature details in the guides, not in the root [README.md](README.md).

### Generated and coupled artifacts

These files change together; keep them in one commit.

| When you change | Also update |
| --- | --- |
| Endpoints, request/response DTOs, statuses, or who may call them in `Module.{Domain}.Api` | The authored specification `api/specs/{domain}.yaml`, first. The NSwag `Module.{Domain}.Client` is generated from it on build; fix its consumers. `ApiContractTests` fails until the host matches. Update any matching `api/*-contract.md`. |
| A message published on Azure Service Bus (new event, subscription, or filter) | Add the subscription rule to [topology.json](src/MessageBus.Topology/topology.json) **and** `messageBusTopology` in [values.yaml](charts/velotime/values.yaml); a chart test keeps them identical. |
| An EF entity or `DbContext` | Add a migration in `src/Module.{Domain}/Migrations/` with `dotnet ef migrations add` and commit the updated model snapshot. |
| User-visible strings in `WebUI.Mud.Client` | Add the key to both [SharedResource.resx](src/WebUI.Mud.Client/Resources/SharedResource.resx) and [SharedResource.nb-NO.resx](src/WebUI.Mud.Client/Resources/SharedResource.nb-NO.resx). |
| The projects in `VeloTimer.sln` | List every non-test project in [VeloTimer.Release.slnf](VeloTimer.Release.slnf) too; the release builds that filter, and `ReleaseSolutionFilterTests` keeps it complete. |
| Helm charts or `topology.json` | Run the chart checks below. |

### Local validation

- **PostgreSQL and Redis integration tests** skip unless their connection variables are set. Run them as the CI `integration` job does with [run-tests-locally](.claude/skills/run-tests-locally/SKILL.md) (`.claude/skills/run-tests-locally/scripts/test-with-postgres.sh`), which starts disposable PostgreSQL 18 and Valkey containers and sets every variable plus `VELOTIME_TEST_REQUIRE_INTEGRATION=true`. New integration variables are read through `src/TestSupport/IntegrationEnvironment.cs` and added to the integration job in [ci.yml](.github/workflows/ci.yml) and to that script. A skipped test is not a pass.
- **Charts** (the CI `charts` job runs these on every pull request): `helm dependency update` for each chart and subchart, `helm lint` and `helm template` for `velotime-library` and `velotime`, then `python3 -m unittest discover -s charts/tests -v`. See the `charts` job in [ci.yml](.github/workflows/ci.yml).
- **Workflows and YAML**: `actionlint` and `yamllint` are installed in the devcontainer.
- **Code reference**: C# doc comments on public types are published as a website ([code reference site](docs/guides/releasing.md#code-reference-site)). A new project is picked up by the globs in [docfx.json](docs/reference/docfx.json) or needs adding there. The site also has an HTTP API page made from `api/*.json`; a new service is added to the list in [index.html](docs/reference/api/index.html).
- **UI**: `playwright-cli` is installed in the devcontainer for browser checks against a running AppHost.

### Skills

Step-by-step procedures live as agent skills in [.claude/skills/](.claude/skills/), read by Claude Code and by VS Code Copilot. Use them instead of improvising:

| Skill | Use when |
| --- | --- |
| [add-ef-migration](.claude/skills/add-ef-migration/SKILL.md) | an entity or `DbContext` changes |
| [update-api-contract](.claude/skills/update-api-contract/SKILL.md) | an endpoint or exposed DTO changes |
| [add-message-event](.claude/skills/add-message-event/SKILL.md) | a message, producer, consumer, subscription, or filter changes |
| [run-tests-locally](.claude/skills/run-tests-locally/SKILL.md) | running tests, including PostgreSQL integration tests |
| [validate-charts](.claude/skills/validate-charts/SKILL.md) | `charts/` or `topology.json` changes |
| [run-and-verify-ui](.claude/skills/run-and-verify-ui/SKILL.md) | verifying UI or end-to-end behavior in the running app |

### Releases

Releases are cut by the [publish workflow](.github/workflows/publish.yml), which runs Versionize to bump `<Version>` and write [CHANGELOG.md](CHANGELOG.md) from Conventional Commits. Pushes to `develop` publish development prereleases; pushes to `master` (promotion PRs from `develop`) publish stable releases. Do not run Versionize, edit `CHANGELOG.md`, or bump versions by hand. The agent projects under `agent/` are a separate release train with their own `<AgentVersion>`, `agent/CHANGELOG.md` and `agent-v*` tags, released by the [agent release workflow](.github/workflows/agent-release.yml); never give them a `<Version>` of their own. See [agent/README.md](agent/README.md).

## Time and Unit Conventions

- Backend services, APIs, messages, and databases represent and persist all times and dates in UTC. Do not store or exchange browser-local times; convert at user-facing boundaries.
- Backend services, APIs, messages, and databases represent and persist quantities in base SI units. Do not store or exchange values in display or customary units; convert at user-facing boundaries.
- User-facing times and units are formatted according to the browser locale or the user's explicit preferences. Keep presentation conversion and formatting in the UI, not in domain logic or persistence.

## Specialist Agent Workflow

The shared architecture and conventions in this file remain the source of truth. The nine workspace agents are configured for selection in the agent picker and for subagent invocation: [Coordinator](.github/agents/coordinator.agent.md), [Planner](.github/agents/planner.agent.md), [Tester](.github/agents/tester.agent.md), [.NET API Developer](.github/agents/dotnet-api-developer.agent.md), [Blazor UI Developer](.github/agents/blazor-ui-developer.agent.md), [Data & Migrations Developer](.github/agents/data-migrations-developer.agent.md), [Messaging & Workers Developer](.github/agents/messaging-workers-developer.agent.md), [Platform & Deployment Developer](.github/agents/platform-deployment-developer.agent.md), and [Code Reviewer](.github/agents/code-reviewer.agent.md). Keep agent models unpinned.

- Handle trivial tasks directly; avoid unnecessary delegation. For substantial work, the Coordinator routes to specialists, assigns non-overlapping ownership, and sequences dependencies. The normal sequence is (Planner →) developer → Tester → Reviewer; use Planner when requirements or design are unsettled. Send requested fixes through the Coordinator to the original owner.
- When work crosses specialist boundaries through shared contracts, the Coordinator assigns one relevant specialist to create/update and validate the contract first (or confirm an existing contract is compatible). Only then delegate dependent implementations with the agreed artifacts, semantics, compatibility decisions, and file ownership. Failed contract validation blocks affected dependents; later revisions return to the contract owner before those implementations resume. Directly selected specialists must report such prerequisites through the Coordinator rather than independently redefine shared contracts. See the [Coordinator contract-first gate](.github/agents/coordinator.agent.md#contract-first-gate).
- When selected directly or delegated, a specialist must stay within its role and must not delegate further. Return a complete report with changed files, contract decisions, checks and exact results, blockers, and the next owner. The Tester adds or updates tests, reports exact outcomes, and never changes production code to suppress a failure. The Reviewer is read-only.
- Do not define `handoffs` or `agents` frontmatter (kept portable across Copilot runtimes); move between agents by selecting the next one and passing the previous report.

## Git Workflow

- `develop` is the development branch and the default base for new work (it was called `v2` until the 2.1.0 cutover); `master` is the release branch. Base on `master` only when explicitly asked.
- Before making changes, start each independent session in a separate Git worktree on a dedicated branch based on the appropriate up-to-date base branch, for example `git worktree add -b <branch> <separate-path> <base-ref>`. Run edits, builds, tests, and commits from that worktree so multiple sessions can work in parallel without sharing working files or an index. Do not make changes directly on the default branch.
- Reuse the session's assigned worktree for sequential specialist handoffs. Parallel editing specialists must use separate worktrees and branches; the Coordinator integrates their commits explicitly. Read-only reviews do not require a new worktree.
- Preserve existing worktrees and uncommitted changes belonging to users or other sessions. Do not switch their branches, stage their files, or remove their worktrees.
- Make atomic commits as work progresses, after each focused, self-contained change passes its relevant checks; do not defer all commits until the end. Stage only the files or hunks belonging to that change, and never commit unrelated work or known-broken intermediate states.
- Use Conventional Commit messages in the format `<type>(<scope>): <imperative summary>`, for example `fix(timing): validate passing timestamps`. Always include a scope: a domain (`timing`, `facilities`, `statistics`, `profiles`, `notifications`, `displays`, `access`, `export`, `conditions`, `challenges`), an area (`webui`, `agent`, `messaging`, `cache`, `platform`, `charts`, `ci`, `devcontainer`, `agents`), or `deps`. `release` is reserved for the publish workflow. Versionize builds the changelog from these messages.

## Architecture

### Microservices Structure

The system is organized as **independent domain services with vertical slices**. Timing, Facilities, Statistics, Profiles, Notifications, Displays, Access, Export, Conditions, and Challenges each follow the layout below; Profiles, Notifications, Displays, Access, Export, Conditions, and Challenges have no Processor (Export's upload worker, Conditions' MET fetcher and Challenges' standings worker run inside their APIs).

```text
src/
├── Module.{Domain}/             # Core: domain logic, EF model, DbContext, and Migrations/
├── Module.{Domain}.Api/         # Service: Minimal API endpoints implementing api/specs/{domain}.yaml
├── Module.{Domain}.Client/      # Client: NSwag client generated from api/specs/{domain}.yaml
├── Module.{Domain}.Interface/   # Contracts: shared DTOs and messages consumed by other services
├── Module.{Domain}.Processor/   # Service: background worker consuming events
├── Module.{Domain}.Migration/   # Runner: applies Module.{Domain}/Migrations at startup
│
├── Agent.Interface/             # Contracts: agent events/commands shared with processors (platform release)
│
├── Module.Common/               # Shared: module storage/cache registration, MigrationWorker, admin authorization
├── ServiceDefaults/             # Shared: Aspire defaults (health checks, OTEL, discovery, resilience)
├── MessageBus.Topology/         # Job: reconciles Azure Service Bus topics/subscriptions from topology.json
├── Bootstrap/                   # Utility: seed data and initialization
├── WebUI.Mud/                   # Service: Blazor Server host and backend-for-frontend (BFF) endpoints
├── WebUI.Mud.Client/            # Components: Blazor pages, components, and localization resources
└── AppHost/                     # Orchestration: Aspire AppHost defining all resources

agent/                           # Agent release train (agent/README.md); moves to its own repository later
├── src/Agent/                   # Library: shared infrastructure for concrete agent implementations (external)
└── src/Agent.Dummy/             # Dev tool: local agent simulator for development/testing only
```

### Service Composition Pattern

Each **domain service** consists of:

1. **`Module.{Domain}` (Core)**: business logic, EF models, and storage
   - `Model/` - entity classes
   - `Service/` - domain services
   - `Storage/` - `DbContext` (with an `IDesignTimeDbContextFactory` for EF tooling)
   - `Migrations/` - EF Core migrations and model snapshot
   - `Mapping/` - entity → DTO mappers (extension methods like `.ToDto()`)
   - `HostingExtensions.cs` - `AddModule{Domain}()` registration

2. **`Module.{Domain}.Api`**: REST service exposing domain operations
   - Minimal APIs grouped by `MapGroup(...)`, with `static` handlers returning `TypedResults.*`
   - Dependency injection via handler parameters
   - Implements the contract in `api/specs/{domain}.yaml`: every endpoint has `WithName(...)` equal to its `operationId`, and `AddOpenApi` calls [UseModuleConventions](src/Module.Common/ModuleOpenApi.cs)
   - Build writes the document the host describes itself with to `artefacts/openapi/` (ignored); [ApiContractTests](src/VeloTime.Platform.Test/ApiContracts/ApiContractTests.cs) compares it with the specification

3. **`Module.{Domain}.Interface`**: service contracts published to consumers
   - DTOs, event messages, constants; **no implementation dependencies**

4. **`Module.{Domain}.Processor`**: event subscription service
   - `IConsumer<TEvent>` handlers (usually also `IConsumerWithContext`) via SlimMessageBus
   - May publish derived events downstream; runs as a separate hosted service/container

5. **`Module.{Domain}.Client`**: typed HTTP client
   - Generated by NSwag from `api/specs/{domain}.yaml` (`OpenApiReference`)
   - Registered by consumers with service discovery, for example `.AddFacilitiesClient().AddDefaultAccessTokenResiliency()`

6. **`Module.{Domain}.Migration`**: migration runner host
   - Runs [MigrationWorker](src/Module.Common/MigrationWorker.cs), which applies pending migrations through `MigrateAsync()` and exits

### Service Boundaries & Communication

- **Each service owns its database schema** - no cross-service DB access
- **Async messaging** via SlimMessageBus on Azure Service Bus for inter-service events
- **HTTP clients** (`.Client` packages) for synchronous calls, resolved through Aspire service discovery

**Event Flow Example:**

1. Agent (Worker Service) emits `PassingObservedV1` (with the agent's `SourcePassingId`) → SlimMessageBus
2. Timing Processor service consumes `PassingObservedV1` → deduplicates on (installation, `SourcePassingId`), persists the passing fact and enqueues `PassingRecordedV1` through the Timing outbox in one transaction
3. Statistics Processor service consumes `PassingRecordedV1` → computes aggregates in Statistics DB (see [docs/replay-safe-statistics-plan.md](docs/replay-safe-statistics-plan.md))
4. WebUI.Mud consumes services via HTTP clients (`.AddTimingClient()`, `.AddStatisticsClient()`)

### Cross-Cutting Concerns

- **`ServiceDefaults`** - OpenTelemetry, service discovery, health checks, resilience (Polly)
- **`Module.Common`** - `AddModuleStorage<T>()`, `AddModuleCache()`, `MigrationWorker<T>`, administration authorization (Access snapshots and the shared `AccessPolicies`; Keycloak is for sign-in only)
- **Keycloak clients** - the `VeloTime.WebUI.Keycloak` and `VeloTime.WebUI.KeycloakAdmin` namespaces are NSwag-generated in `WebUI.Mud` from `api/keycloak.yaml` and `api/keycloak-admin.yaml`
- **Instrumentation** - name new `ActivitySource`s and meters `"VeloTime.Module.{Domain}"` (Timing, Facilities, and Statistics define meters today)

## Key Naming Conventions

- **Projects**: `VeloTime.Module.{Domain}.{Layer}` (e.g., `VeloTime.Module.Timing.Api`)
- **Classes**: `{Entity}Service`, `{Event}Handler`, `{Domain}DbContext`, `{Entity}Mapper`
- **Migrations**: EF timestamp prefix plus a descriptive name, e.g. `20261019105522_AddTransponderOwnerSurrogateKey.cs`
- **DTOs**: suffix `DTO` or match the entity name (e.g., `InstallationDTO`)
- **Events**: suffix `Event` or `Command` (e.g., `PassingEvent`, `InstallationLayoutEvent`)

## Database & Migrations

- **Provider**: PostgreSQL with EF Core, snake_case naming convention
- **Connection**: every module uses the `"velotimedb"` connection, registered with `builder.AddModuleStorage<TContext>(connectionName: "velotimedb")`
- **Schemas**: each module owns a default schema (`timing`, `facility`, `statistics`, `profiles`, `notifications`, `displays`, `access`, `export`, `conditions`, `challenges`, `agent`); EF history is kept in `ef.__ef_migrations_history`
- **Migrations path**: `src/Module.{Domain}/Migrations/`. The `src/Module.{Domain}.Migration/` projects only run them.
- Migration runners apply pending migrations at startup through `MigrateAsync()`; see [MigrationWorker.cs](src/Module.Common/MigrationWorker.cs).
- **Releases overlap**: the previous release keeps serving against new migrations and topology during a rollout. Expand in one release and contract in the next: drop or rename a column or table, make a column `NOT NULL`, remove a topology rule, or break an API contract in `api/specs` only once the release before stopped using it. The `release-compat` check flags these; tick **Contract step** or **Maintenance release** in the PR description. See [the compatibility rule](docs/production-cluster-plan.md#compatibility-rule-for-migrations-and-topology) and [maintenance releases](docs/guides/deployment.md#maintenance-releases).

## Agent Infrastructure

**`agent/src/Agent/`** is a **shared infrastructure library** for building concrete timing agent implementations. Concrete agents that integrate with specific hardware timing systems live **outside this solution** and reference `VeloTime.Agent` as a dependency.

- `HostingExtensions.cs` exposes `ConfigureAgent()` — the entry point all concrete agents must call
- Manages Azure Service Bus connection, enrollment and token refresh (`Enrollment/`), outbox pattern, OTEL, and the agent identity
- `MessagingService` handles publishing `PassingObservedV1`, `InstallationLayoutEvent`, etc. to the message bus
- `AgentDbContext` provides a local outbox store to prevent duplicate event delivery
- `Handler/` contains the control command handlers (pause, resume, capability report requests, passing replays), consumed from `velotime-agent-control` on a per-agent subscription
- `Capabilities/CapabilityReporter` sends `AgentCapabilitiesV1` built from registered `IAgentCapabilityProvider`s; `Replay/` runs `AgentStore` replays from the local store and `Source` replays through an optional registered `Replay/IPassingReplaySource` (`PassingReplayWorker`), with resume checkpoints

**`src/Agent.Interface/`** defines the shared contracts (events/commands) used by both agents and the processors that consume them (e.g., `PassingObservedV1`, `InstallationLayoutEvent`).

**`agent/src/Agent.Dummy/`** is a local in-solution agent simulator used for development and testing only.

**Building a concrete agent (outside this solution):**

```csharp
var builder = Host.CreateApplicationBuilder(args);
builder.ConfigureAgent();  // registers all agent infrastructure
builder.Services.AddHostedService<MyHardwareWorker>();
var app = builder.Build();
await app.RunAsync();
```

The agent's ID is injected as the `AgentId` header on every outbound message so downstream processors can correlate events to a specific installation. Deployed agents set only `Agent:AgentId` and `Agent:EnrollmentCode` (the code carries the API address) and get short-lived Service Bus tokens and their settings from the Timing API ([agent enrollment](docs/guides/agents.md#agent-enrollment-and-tokens)); local development and tests use static mode, `VELOTIME_AGENT` plus `ConnectionStrings__MessageBus`.
