# VeloTime agents

The timing agent projects, kept apart from the platform so they can move to a repository of their
own later:

| Project | What it is | Published as |
| --- | --- | --- |
| [src/Agent](src/Agent) | `VeloTime.Agent`, the library concrete timing agents (X2, P3, ...) build on: `ConfigureAgent()`, enrollment, outbox, control commands, replays | NuGet package `VeloTime.Agent` (GitHub Packages) |
| [src/Agent.Legacy](src/Agent.Legacy) | The one-off VeloTimer v1 migration agent ([plan](../docs/legacy-statistics-migration-plan.md)) | Image `ghcr.io/asbjorjo/velotime-agent-legacy` |
| [src/Agent.Dummy](src/Agent.Dummy) | Local agent simulator for development and tests | Image `ghcr.io/asbjorjo/velotime-agent-dummy` |
| [deploy/agent-legacy](deploy/agent-legacy/README.md) | Docker Compose for running the legacy agent outside the cluster | |

They are still projects in `VeloTimer.sln`, built and tested with it (agent tests are in
`src/VeloTime.Workers.Test`). They use the platform's contracts through project references:
`VeloTime.Agent.Interface`, `VeloTime.Module.Timing.Interface` and `VeloTime.ServiceDefaults`, which
stay in the platform release. The packed `VeloTime.Agent` depends on those packages at the platform
version of the commit it was released from.

## Releases

The agents have their own release train, separate from the platform's:

- **Version**: `<AgentVersion>` in [Directory.Build.props](Directory.Build.props), shared by every
  project here. The projects declare no `<Version>` of their own (CI's version check fails if one
  does). The platform's Versionize can't parse `$(AgentVersion)`, so it leaves them alone.
- **Versionize**: [.versionize](.versionize) defines the `agent` project: only commits that touch
  `agent/` count, the CHANGELOG is [CHANGELOG.md](CHANGELOG.md) here, and tags are `agent-v<version>`.
  Run it from the repository root with `--configDir agent --proj-name agent`.
- **Workflow**: [agent-release.yml](../.github/workflows/agent-release.yml). Development Release calls
  it after each tested push to `develop`, after the platform publish, with prerelease `alpha`: a push
  with `feat`/`fix` commits touching `agent/` publishes an agent alpha, anything else publishes
  nothing. It pushes a `chore(release): agent <version>` commit and tag, the `VeloTime.Agent` package
  and both images, and sets the legacy agent's image tag in the `velotime-migration` chart
  (`charts/velotime-migration/charts/velotime-agent-legacy/values.yaml`, `image.tag`).
- **Stable release**: run **Agent Release** by hand on `develop` with `prerelease` empty (and
  `release-as` to pick a version). That also creates the `agent-v<version>` GitHub Release, not
  marked latest, so the repository's latest release stays the platform's.
- **Platform release**: Publish passes `-p:VeloTimeRelease=platform`, and
  [Directory.Build.targets](Directory.Build.targets) makes the agent projects neither packable nor
  publishable then, so platform releases no longer build agent packages or images.

The train starts at `2.9.0-alpha.0`, the first version above `2.8.0-alpha.0` (the last platform
release that still shipped the agents), so `VeloTime.Agent` package versions keep rising for agents
that float on the latest version and the first agent release doesn't reuse a published version. Until
that release runs, the legacy agent chart keeps the `2.8.0-alpha.0` image.

Use the usual Conventional Commit scope `agent` for changes here. A commit that touches both `agent/`
and the platform counts for both releases.

## Moving to a repository of its own

Copy `agent/` with its history (`git filter-repo --subdirectory-filter agent`), then:

- Replace the three platform project references in `src/Agent/VeloTime.Agent.csproj` with package
  references to the published platform packages, and copy the package versions it needs from the
  root `Directory.Packages.props`.
- In `.versionize`, set the project `path` to `.` (or drop `projects` and keep `tagTemplate` and
  `versionElement`), and move `agent-release.yml` and the Versionize tool manifest across.
- Move the agent tests out of `src/VeloTime.Workers.Test`.
- In this repository, point the `velotime-agent-legacy` chart and the AppHost at the published image
  instead of the project, and drop `agent/` from `VeloTimer.sln`.
