# Publishing

Pushes to `develop` (the development branch, called `v2` until the 2.1.0
cutover) automatically run the
[Development Release workflow](../../.github/workflows/development-release.yml). It first
runs the full [CI workflow](../../.github/workflows/ci.yml) (checks, unit, charts,
PostgreSQL/Valkey integration and the Release publish test) on the pushed commit;
only when that passes does it call the reusable
[Publish workflow](../../.github/workflows/publish.yml) with the
`alpha` prerelease identifier. Versionize retains its
`--exit-insignificant-commits` behavior: pushes without significant commits do not
publish a new version and leave the rolling prerelease unchanged. Such runs stop
with Versionize's existing nonzero exit status.

Successful alpha builds publish NuGet packages to GitHub Packages and container
images to GHCR. The workflow pushes version commits and tags back to the branch
and updates chart image tags and `appVersion` to the published version. Packages
and images use unique versions such as `2.1.0-alpha.2`. After successful
publishing, the development workflow creates or updates the single
[rolling alpha prerelease](https://github.com/asbjorjo/VeloTimer/releases/tag/alpha)
and moves its `alpha` tag to the exact published commit. It is never marked as
the latest stable release. Failed publishes do not advance the rolling release.
Helm chart packages are not published by the development workflow.

Development runs are serialized without cancelling active publishing; newer
pushes may replace pending runs. Publish releases the commit its run tested. If
someone pushed to the branch by the time it starts, or before it has pushed the version
commit and tag (which it does before building anything), it publishes nothing and
the run for the newer push releases both. Commits the release bot pushed itself
(version, chart and back-merge commits) start no run, so when only those moved the
branch, Publish versions on top of them instead: a merge that lands while the previous
release is still running is still released. A run that claimed a version and then failed
(for example a registry error while pushing images) can be re-run, or for `master` started by
hand: it finishes publishing that version. The chart image tag commit is rebased
onto anything merged while the images were built. Version commits, chart tag commits and version
tags are pushed with the release bot GitHub App's token when the repository has
it configured, so they can bypass branch rulesets; otherwise with `GITHUB_TOKEN`.
See [release bot setup](../release-bot-setup.md). The Development Release
workflow skips pushes made by the release bot (`velotime-release-bot[bot]`), so
publishing does not trigger itself. Packages, images and the `alpha`
tag still use `GITHUB_TOKEN`, which must be allowed to write packages and move
the `alpha` tag.

Pushes to `master` (the promotion PR from `develop`, merged with a merge commit) run the
[Production Release workflow](../../.github/workflows/production-release.yml): the full
CI, then Publish with no prerelease label, so versionize releases the stable
version (`2.1.0-alpha.N` plus a `feat` commit gives `2.1.0`). It then publishes the
Helm charts for that version to GHCR (chart version = release version, at
`oci://ghcr.io/asbjorjo/charts/velotime`), creates the `v<version>` GitHub Release
marked latest (notes from the release's CHANGELOG sections, plus the prereleases a promotion brings;
the Release Notes workflow rewrites existing releases the same way), and merges `master` back into `develop` so the next alphas build on
the released version. A manual run can set `release_as` to force a version;
versionize refuses one below the current version or one whose tag exists.

The agent projects under [agent/](../../agent/README.md) (the `VeloTime.Agent` library and
`Agent.Dummy`) are not part of this release: Publish packs and publishes the solution with
`-p:VeloTimeRelease=platform`, which leaves them out. They have their own version
(`<AgentVersion>` in `agent/Directory.Build.props`), CHANGELOG and `agent-v*` tags, released by the
[Agent Release workflow](../../.github/workflows/agent-release.yml). Development Release calls it after
the platform publish, so a push to `develop` with `feat`/`fix` commits touching `agent/` publishes an
agent alpha; see [agent/README.md](../../agent/README.md) for stable agent releases.

Promotion PRs into `master` use **Create a merge commit**, never squash: `master`
then holds `develop`'s commits, so `develop` is not shown hundreds of commits
ahead, and `git log --first-parent master` lists one merge per release. The
merge commit takes the PR title as its subject (repository setting), so title
promotion PRs like any other, for example `feat(platform): release VeloTime 2.3.0`;
Versionize reads that type. Commits into `develop` stay squash-merged.

If nothing landed on `develop` since the promotion, the back-merge fast-forwards
`develop` to `master`. Otherwise it is a merge commit, which conflicts on the
release version files (`<Version>` in each `.csproj`, the charts' `Chart.yaml` and
`values.yaml`, and `CHANGELOG.md`) when `develop` has published another alpha since;
the job resolves those hunks to `master`'s side. If anything else conflicts, the
job fails with a summary and the merge is done by hand.

A hotfix (a PR from a branch off `master` into `master`) releases a version older than
`develop`'s prereleases, for example `2.3.1` while `develop` is on `2.4.0-alpha.N`. Then the
back-merge keeps `develop`'s `<Version>`, chart `appVersion` and image tags, which must match
the latest tag reachable from `develop`; only the charts' `version` takes the released value,
every chart's `velotime-library` dependency is pinned to the library version that comes across,
and `master`'s CHANGELOG section is inserted above `develop`'s first older entry.
Other hotfix changes to project files, `Chart.yaml` and `values.yaml` are merged by
`.github/scripts/merge-hotfix-files.py`; if one conflicts with `develop`, the job fails with a summary.

Manual Publish runs remain available: leave `prerelease` empty for the existing
stable publishing behavior or supply an identifier such as `alpha` or `beta`.
Successful manual Publish runs still trigger the
[GitHub Release workflow](../../.github/workflows/github-release.yml), creating
version-specific releases rather than updating the rolling `alpha` prerelease.
The GitHub Release workflow's compatibility changes must also be present on the
default branch, where GitHub evaluates its `workflow_run` trigger.

## Code reference site

The [Code Reference workflow](../../.github/workflows/code-reference.yml) turns the C# doc comments into a
website with [docfx](https://dotnet.github.io/docfx/), adds an [HTTP API page](https://asbjorjo.github.io/VeloTimer/api/)
for browsing the endpoints and models of every service, and publishes it to GitHub Pages at
<https://asbjorjo.github.io/VeloTimer/> on every push to `master`, so it describes the latest stable
release. It covers public types only; [docs/reference/](../reference/) holds the project list, the
exclusions (migrations, generated clients) and the front page. Pull requests that change that setup
build the site without publishing it.

The HTTP API page ([docs/reference/api/index.html](../reference/api/index.html)) shows the OpenAPI documents that the
Release build writes to `api/` with [Scalar](https://github.com/scalar/scalar), pinned in
[docs/reference/package.json](../reference/package.json). It is read-only: it sends no requests. Add a new service to
the list in that page; `ReferenceSiteTests` checks it.

One-time setup: **Settings > Pages > Source: GitHub Actions**. Until then the deploy job fails; no
release depends on it.

Preview it locally at <http://localhost:8080>. docfx needs the clients that a Release build generates,
and leaves out the "view source" links when run from a Git worktree:

```shell
dotnet tool restore
npm ci --ignore-scripts --prefix docs/reference
OIDC_AUDIENCE=https://build.invalid dotnet build VeloTimer.Release.slnf --configuration Release
dotnet tool run docfx -- docs/reference/docfx.json --serve
```
