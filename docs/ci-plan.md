# CI and release pipeline plan

Status: **approved** 2026-12-01 with the suggested answers (see [Decisions](#decisions)). Being implemented in the [rollout](#rollout) steps.

## Goals (owner's minimum)

1. Unit tests on every pull request.
2. Full integration tests (PostgreSQL, Redis, Release publish) on pull requests into branches that deploy.
3. Development release builds from a development branch.
4. Production release builds from the production branch (`master`, possibly renamed `main`).

## Where we are today (2026-11-30)

| Workflow | Trigger | What it does |
| --- | --- | --- |
| `development-release.yml` | push to `v2` | Calls `publish.yml` with `prerelease: alpha`: versionize bump, build, NuGet + GHCR images, commits the image tag into `charts/*/values.yaml`, tags `v2.1.0-alpha.N`, moves the rolling `alpha` release. **Runs no tests.** |
| `publish.yml` | `workflow_dispatch`, `workflow_call` | As above; stable when `prerelease` is empty. |
| `github-release.yml` | after a dispatched Publish | Writes a GitHub Release from the versionize changelog. |
| `charts-ci.yml` | push/PR to `master`, `charts/**` | Helm lint/template/package + `charts/tests`. **Not run for `v2` PRs**, where all chart work happens. |
| `charts-publish.yml` | push to `master`, `charts/**` | Pushes OCI charts to GHCR. |

The test workflow (`ci.yml`) was removed in 3440ba75. Before that it ran a `unit` job on pushes to `v2` and an `integration` job only for `master`, and since #249 it ignored pull requests entirely.

Deploys: the development cluster runs Flux with a `GitRepository` on branch `v2` (5 min interval) and a `HelmRelease` built from `./charts/velotime` in that repo. A push to `v2` deploys once the publish job commits the new image tag. **So `v2` is the deploying branch today, and nothing tests what lands there.** The production cluster has Flux installed but no VeloTime release yet.

Facts that shape the design:

- The repo is public, so standard GitHub-hosted runners are free. Runtime matters for feedback speed, not money.
- The last unit run took about 5 minutes end to end; `VeloTime.Platform.Test` alone takes 2 min 14 s. The Release WebUI publish test took over 10 minutes, almost all of it waiting for idle MSBuild nodes to release its output; with build servers disabled it takes about 3.
- Without database variables about 285 tests skip (one unit run: Facilities.Api 36, Workers 63, Statistics.Api 43, Profiles.Api 35, ...).
- Some PostgreSQL tests do not skip; they **return early and pass** (`if (string.IsNullOrWhiteSpace(admin)) return;` in Workers, Timing.Api, Facilities and Statistics.Api tests). A green run can hide them.
- The old `integration` job set only six of the variables the tests read. It never set `VELOTIME_TEST_REDIS`, `VELOTIME_TEST_POSTGRES`, `PROFILES_TEST_POSTGRES_ADMIN_CONNECTION` or `VELOTIMER_PUBLIC_STATISTICS_POSTGRES`, so those tests never ran in CI.
- Mismatched `<Version>` in csproj files broke versionize after #210, #224 and #240.
- PRs are squash-merged with the PR title as the commit subject. Versionize only releases on `feat`/`fix` (and breaking) commits, and breaking markers are banned until v2 merges to master.

## Branch model

Cutover (before #103 merges, owner 2026-12-04):

- `v2` is renamed to `develop`. PRs target it, it deploys to development, it builds `X.Y.Z-alpha.N`. Workflows, AGENTS.md, Dependabot and the infra `GitRepository` patch name `develop`; the `devel` ruleset covers `develop`. A version-named branch would read wrong once v3 exists.
- `master` is production. It only moves through a promotion PR from `develop`, merged with a merge commit (the `main` ruleset allows only merge commits, and the merge commit takes the PR title as its subject). `git log --first-parent master` shows one merge per release; `develop` is 0 commits ahead after each release instead of growing by every squashed promotion (it was 803 ahead after 2.2.0, when promotions were squash merges). The push to `master` runs a stable versionize bump (`2.1.0` first), images, charts and a GitHub Release, then merges `master` back into `develop` so the release commit and csproj versions don't drift apart (a fast-forward when `develop` hasn't moved since the promotion).
- Hotfixes: branch from `master`, PR into `master`, same back-merge, except that `develop` keeps its own prerelease versions (`2.4.0-alpha.N` after a `2.3.1` hotfix) and takes the chart version, `master`'s CHANGELOG section and the hotfix's other changes. The `master` ruleset requires `ci / ci-ok`, which only the develop-push run reports, so a hotfix PR (which reports `ci-ok`) needs a bypass or `ci-ok` added to the ruleset.

## Workflow layout

One test workflow with one required check, plus the release workflows gated on it.

### `ci.yml` (new)

Triggers: `pull_request` (any base, including drafts and stacked PRs), `push` to `develop`/`master`, `workflow_call` (used by the release workflows), `workflow_dispatch`.

`concurrency: ci-${{ github.event.pull_request.number || github.ref }}` with `cancel-in-progress: true` for pull requests only.

Jobs:

| Job | Runs when | Contents | Est. time |
| --- | --- | --- | --- |
| `checks` | always | Version consistency (below), `actionlint`, the API contract lint ([redocly.yaml](../redocly.yaml)), PR title check (Conventional Commit with a scope, no `!`/`BREAKING CHANGE`) | < 1 min |
| `unit` | always | `dotnet test VeloTimer.sln` with no database variables, plus the Node tests. Uploads TRX and writes the job summary. | ~5 min |
| `charts` | `charts/**` or `topology.json` changed (paths filter inside the job, not on the trigger) | Today's `charts-ci.yml` steps, for `develop` PRs too | ~1 min |
| `integration` | base or ref is `develop`/`master`, PR not draft; or `workflow_call`/dispatch | PostgreSQL 18 (the UpCloud version, `terraform/database` in velotime-infra) + Valkey service containers, every test variable set, `VELOTIME_TEST_REQUIRE_INTEGRATION=true`, full `dotnet test` minus the publish test. Skip audit (below). | ~6-8 min |
| `release-publish` | same as `integration` | `src/WebUI.Publish.Test` alone (`VELOTIME_TEST_RELEASE_PUBLISH=true`), which publishes WebUI in Release without building the Platform tests, in parallel so it doesn't stretch the integration job | ~3 min (was ~17 min until its publish stopped waiting on idle MSBuild nodes) |
| `ci-ok` | always (`if: always()`) | Fails unless every needed job succeeded or was skipped on purpose. **This is the only required check.** | seconds |

A single aggregating check avoids the usual trap where a path- or branch-filtered job never reports and blocks a PR forever, and lets jobs change without editing branch rules.

`unit` runs on draft PRs because it is cheap and free. `integration` starts when the PR is marked ready (`ready_for_review` is in the trigger types). The exception is the long-lived draft `develop` → `master` PR: every push to `develop` (the release bot's included) updates it, and Development Release has already run the full suite on that commit, so `checks`, `unit` and `charts` skip it until it is marked ready.

`charts-ci.yml` folds into `ci.yml`. `charts-publish.yml` stays.

### `development-release.yml` (changed)

```
push to develop → ci.yml (workflow_call: unit + integration + charts) → publish.yml (alpha) → update rolling alpha
```

The publish job `needs` the test job, so a failing push never builds an image and never deploys. This also covers direct pushes, which still happen (3440ba75 was one). Cost: a dev deploy takes about 15 minutes instead of 4. The push run repeats what the PR already ran, because the squash commit is a new tree; on a free public repo that is the price of not shipping untested merges.

### `production-release.yml` (added for the v2 cutover)

`push` to `master` → `ci.yml` → `publish.yml` with no prerelease → charts publish → GitHub Release (replaces the `workflow_run` hop in `github-release.yml`) and back-merge into `develop`. `charts-publish.yml` no longer runs on its own for pushes to `master`, which would race the version bump. Promotions were squash merges up to 2.2.0 and are merge commits from 2.3.0 on: the back-merges already made every released `master` commit an ancestor of `develop`, so the switch needs no history repair, and the next promotion merges without conflicts. The first promotion (#103, titled `feat(...)`) releases `2.1.0`; a manual run can pass `release_as`, which versionize refuses below the current version or for an existing tag (a stray `v2.0.0` tag from February 2026 exists). Production Flux should follow the **OCI chart in GHCR** pinned to a version, bumped by an infra PR, rather than a git branch: production only changes when someone promotes it. The app charts' `version` is the release version (`charts-publish.yml` sets it), so one number pins the chart and its images: velotime-infra's production `OCIRepository` tag for `velotime`.

## Branch protection

Use rulesets (the repo already has one for the default branch).

- `develop` (ruleset `devel`): require a pull request, require `ci-ok`, squash only, block force-push and deletion. Bypass: the repository admin (for emergencies) and the release workflow, which pushes the `chore(release)` and `chore(charts)` commits. GITHUB_TOKEN can't bypass a ruleset, so the publish workflows push with the release bot GitHub App's token (#254, set up as in [release-bot-setup.md](release-bot-setup.md)). The app is the ruleset's bypass actor.
- `master` (ruleset `main`): require `ci-ok`, merge commits only, no linear-history rule, block force-push and deletion. Repository setting: default merge commit message "Pull request title" (blank body), so Versionize reads the promotion PR's type. Bypass: the repository admin and the release bot app (stable version commit, chart commit).
- "Require branches to be up to date" off: with squash merges and the post-merge test run on `develop`, it would only add rebase churn.

## Test-skip safeguards

The old guard was `CiWorkflowTests` checking the workflow file. Replace it with checks that look at what actually ran:

1. **Fail instead of skip.** Add `TestSupport/IntegrationEnvironment.cs` with `Get(string name)`: returns the variable, or, when `VELOTIME_TEST_REQUIRE_INTEGRATION=true` and it is missing, throws. Move every `GetEnvironmentVariable("..._TEST_...")`, every `Skip = "Set ..."` attribute and every early `return;` onto it. Local runs and the unit job keep today's opt-in behaviour.
2. **Audit skips after the run.** A small script (successor to `summarize-test-results.py`) reads the TRX files. In `integration` it fails if any test was skipped for a reason other than an allowlisted one: `Pending Phase N` requirement tests (see [replay-safe statistics plan](replay-safe-statistics-plan.md)), the Playwright browser tests, and the publish test (run by its own job). It also writes the per-project pass/fail/skip table and slowest tests to the job summary, as before.
3. **Floor on executed tests.** The same script (`audit-skipped-tests.py`) fails if a test project produced no executed tests in the integration job, which catches a project silently dropping out of the solution.

## Version consistency

Run in `checks` on every PR:

- Every csproj that has `<Version>` must have the same value, and it must equal the version in the latest `v*` tag reachable from the base branch. This is the `grep -rho '<Version>...' | sort | uniq -c` check from the project notes, failing with the list of offending files.
- Every new csproj that isn't a test project must have a `<Version>`. A missing one is how #210, #224 and #240 broke release.
- `dotnet tool run versionize -- --dry-run --pre-release alpha --skip-dirty` on PRs into `develop`, so anything else versionize would reject fails on the PR and not after merge.

## Caching and speed

- NuGet: `actions/cache` on `~/.nuget/packages` keyed on `Directory.Packages.props`, all `*.csproj` and `.config/dotnet-tools.json`. (Lock files would allow `setup-dotnet`'s built-in cache, but are not worth adding for this alone.)
- Build once per job with `dotnet build` then `dotnet test --no-build`, so the summary separates compile time from test time.
- No cross-job build artifact sharing at first. Splitting `unit` by test project in a matrix is the next lever if it grows past ~8 minutes.
- Service containers start in parallel with checkout and restore, so PostgreSQL adds little wall time.

Expected wall time per PR: ~5 min for a PR into a feature branch, ~12-14 min for a ready PR into `develop` (dominated by the publish test, which runs in parallel).

## Rollout

0. Done: release workflows push with a GitHub App token (#254, #271). The app still has to be added as a bypass actor when step 3 adds the `v2` ruleset.
1. Done (#266): `ci.yml` with `checks`, `unit`, `charts`, `ci-ok`. Make `ci-ok` required on `v2`.
2. Done (#268): `IntegrationEnvironment` helper and test refactor; `integration` + `release-publish` jobs with the skip audit. Fix whatever the newly enabled Redis/Profiles/public-statistics tests turn up.
3. Gate `development-release.yml` on `ci.yml` (CI no longer runs separately on pushes to `v2`); add the `v2` ruleset requiring `ci-ok` and `pr-title`, with the release bot app as bypass actor.
4. Cutover: `production-release.yml` (#320), then the `develop` rename with workflows and docs, `ci-ok` required on `master`, development Flux on `develop` and production Flux on OCI charts (velotime-infra).

Each step is one PR. Steps 1 and 2 can land before the owner decides anything about production.

## Decisions

Confirmed by the owner 2026-12-01 (all as suggested):

1. Development releases wait for the full test run on the push to `v2`, even though a dev deploy goes from about 4 to about 15 minutes.
2. `master` keeps its name; no rename to `main`.
3. `v2` is renamed to `develop` at the v2 cutover, not before.
4. Release commits are pushed with a GitHub App token (#254, [release-bot-setup.md](release-bot-setup.md)), not a PAT.
5. Coveralls is dropped. The lcov output can be uploaded as an artifact later if coverage is wanted.
6. CI's PostgreSQL matches the UpCloud managed version: 18.
7. Playwright browser tests stay out of CI for now; a nightly job on `develop` comes later.
8. `perf`/`refactor`-only merges keep not publishing. The PR title check warns when a PR touching `src/` uses a type that does not release.
