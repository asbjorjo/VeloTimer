<div id="top"></div>
<!--
*** Thanks for checking out the Best-README-Template. If you have a suggestion
*** that would make this better, please fork the repo and create a pull request
*** or simply open an issue with the tag "enhancement".
*** Don't forget to give the project a star!
*** Thanks again! Now go create something AMAZING! :D
-->



<!-- PROJECT SHIELDS -->
<!--
*** I'm using markdown "reference style" links for readability.
*** Reference links are enclosed in brackets [ ] instead of parentheses ( ).
*** See the bottom of this document for the declaration of the reference variables
*** for contributors-url, forks-url, etc. This is an optional, concise syntax you may use.
*** https://www.markdownguide.org/basic-syntax/#reference-style-links
-->
[![Build pre-release](https://github.com/asbjorjo/VeloTimer/actions/workflows/development-release.yml/badge.svg?branch=develop)](https://github.com/asbjorjo/VeloTimer/actions/workflows/development-release.yml)
<br/>
[![Contributors][contributors-shield]][contributors-url]
[![Forks][forks-shield]][forks-url]
[![Stargazers][stars-shield]][stars-url]
[![Issues][issues-shield]][issues-url]
[![MIT License][license-shield]][license-url]
[![LinkedIn][linkedin-shield]][linkedin-url]



<h3 align="center">Velo Timer</h3>

  <p align="center">
    An application for turning data from a velodrome timing system into helpful or interesting statistics for riders and coaches.
    <br />
    <!-- <a href="https://github.com/asbjorjo/VeloTimer"><strong>Explore the docs »</strong></a>
    <br />--!>
    <br />
    <a href="http://velotimer.azurewebsites.net/">View Demo</a>
    ·
    <a href="https://github.com/asbjorjo/VeloTimer/issues">Report Bug</a>
    ·
    <a href="https://github.com/asbjorjo/VeloTimer/issues">Request Feature</a>
  </p>
</div>



<!-- TABLE OF CONTENTS -->
<details>
  <summary>Table of Contents</summary>
  <ol>
    <li>
      <a href="#about-the-project">About The Project</a>
      <ul>
        <li><a href="#built-with">Built With</a></li>
        <li><a href="#backend-cache-consistency">Backend cache consistency</a></li>
      </ul>
    </li>
    <li><a href="#roadmap">Roadmap</a></li>
    <li><a href="#contributing">Contributing</a></li>
    <li><a href="#license">License</a></li>
    <li><a href="#contact">Contact</a></li>
    <li><a href="#acknowledgments">Acknowledgments</a></li>
  </ol>
</details>



<!-- ABOUT THE PROJECT -->
## About The Project

The main purpose of this is to provide a way of turning passing data from the timing system at a velodrome into meaningful data and tools for coaches and riders.
An aside is to produce fun statistics for riders and track owners.

### Profile display preferences

Signed-in users can independently choose distance, speed, and time display preferences under
**Profile → Units and time**. Distance is shown in metres or feet; speed in
km/h, mph, or m/s. Time can use the browser zone, UTC, or a selected named IANA
zone. Browser time follows the current device zone detected after the page becomes
interactive; it is not a persisted fixed offset. A named zone is saved by its IANA
ID. Anonymous viewers use metres, km/h, and browser time.

Dates, timestamps, and calendar/time inputs follow the resolved UI language by
default, independently of the time zone. **Date and time format** can instead
persist browser format, English, or Norwegian Bokmål. Choosing **Follow UI
language (default)** clears that override; later language changes then update the
date/time format too. Numeric formatting continues to use the browser locale.

These choices affect presentation only: backend times remain UTC and quantities
remain SI (including distances in metres). Public statistics speed values on the
wire remain km/h for samples, public results, and best-results APIs. Public
`minSpeed`/`maxSpeed` query values and shareable URLs are canonical km/h even when
entered in another display unit; the UI converts the entry at the presentation
boundary. Durations and rolling observation windows
are unchanged.

Registration calendar dates and ownership date filters use the selected zone. A
registration date is inclusive; its end is the start of the following calendar
day, exclusive. Day boundaries follow zone rules, so DST days need not be 24 hours.
Date filters retain their selected zone and UTC interval if preferences later change.

### Public filtered statistics

The public Statistics results view uses `/statistics/{facilityId}/{itemId}/{configurationId}`.
The initial `/statistics` selection is the first alphabetical facility, item named
`Lap`, and first eligible configuration (stable ID tie-breakers). The existing
best-times homepage remains separate and unchanged.

Each row is an individual recorded result with public profile name, elapsed duration
and average speed in **km/h**. Private profiles and entries without a linked profile
are excluded in the Statistics database on every request; result responses are no-store.
Simple configurations resolve their two coursepoints to the same facility; Multi
configurations inherit their Simple parent's points. Discovery does not require results.
Each results request validates only its selected configuration/item and, for Multi,
the Simple parent and its item. It resolves each distinct selected endpoint's facility
once, without fetching coursepoint names or depending on unrelated discovery options.
Unavailable defaults, invalid explicit selections, legacy references and upstream failures
are explicit states rather than silent fallback.

Name search is a trimmed, case-insensitive **literal substring**. Optional minimum/
maximum duration and speed bounds are inclusive, nonnegative and ordered. Duration
filters use invariant `hh:mm:ss.fff`, or `d.hh:mm:ss.fff` beyond 24 hours; speed bounds
use finite invariant km/h numbers. Speed bounds compare against the same unrounded
`stored speed * 3.6` km/h value returned in each row, so round-tripped result speeds
remain included at either equal bound. Filtering, newest-first sorting and composite
completion-timestamp/UUID keyset paging execute in PostgreSQL. Pages contain 25 results,
Previous/Next cursors and no total count; no numbered offsets or client-side table paging.

Example shareable URL (replace the selection IDs with discovery IDs):

```text
/statistics/00000000-0000-0000-0000-000000000001/00000000-0000-0000-0000-000000000002/00000000-0000-0000-0000-000000000003?name=Alice&minTime=00%3A00%3A20.000&maxTime=00%3A01%3A00.000&minSpeed=20&maxSpeed=60
```

`GET /api/statistics/public/discovery` is anonymous on the API and browser BFF.
`GET /api/statistics/public/results` and the All results pages (`/results/...`) need a signed-in user (any
account; 401 otherwise, and the pages redirect to sign-in). Results require `facilityId`, `itemId` and
`configurationId`; the other filter keys match the example. Paging adds URL-encoded
`cursor=<UTC O timestamp>|<entry UUID>` and `direction=next` or `previous`. Preserve
all timestamp fractional digits and reset pagination when applying filters/selections.
Invalid/malformed queries return 400; Facilities dependency failures return explicit
502/503 errors. Existing admin routes remain authorized.

See [the public API contract and PostgreSQL query handoff](api/statistics-public-contract.md)
for exact DTOs, cursor encoding, Simple/Multi eligibility and index prerequisites.

#### Statistics database deployment

The `statistics_public_indexes` migration adds a selection/keyset B-tree and a partial
public-profile name trigram GIN index to the **Statistics-owned database** only.

- PostgreSQL must provide `pg_trgm` installed in the **`public` schema**, or the
  migration role must have permission to install it there. Verify database/schema
  privileges, target-table ownership or equivalent index creation/drop authority,
  and that `gin_trgm_ops` resolves on the deployment search path. An extension already
  installed in another schema needs an approved prerequisite resolution:
  `CREATE EXTENSION IF NOT EXISTS` does not relocate it.
- The EF migration uses `CREATE INDEX CONCURRENTLY` with transaction suppression.
  Use the existing migration worker or an executor supporting nontransactional
  statements; **do not wrap the migration/script in an enclosing transaction**.
  Rollback (`Down`) drops the two indexes concurrently outside transactions and
  deliberately **retains `pg_trgm`**, which may have other dependants.
- Concurrent builds are not atomic. After a failed/cancelled build or migration-worker
  retry failure, **do not blindly retry**: inspect migration history and both indexes'
  `pg_index` validity/readiness flags. A build may leave an invalid index, or a valid
  index before history is recorded. If this migration remains pending, obtain operator
  approval for targeted concurrent cleanup of only its remnants before retrying:
  `statistics.ix_stats_profile_public_name_trgm` and
  `statistics.ix_statistics_entry_facility_item_config_time_end_id`.
  Cleanup must run outside a transaction; never remove unrelated indexes or add
  `IF NOT EXISTS` to the build to silently accept an invalid index.
- Check disk headroom, replication impact, long-lived transactions and statement
  timeouts before deployment. Concurrent DDL can still wait and consumes resources;
  these indexes add storage and write costs.

Isolated PostgreSQL validation used 1.2 million synthetic results with a warm local
cache and demonstrated ordered/keyset B-tree scans and reduced work for selective
trigram searches. This is **not a production performance guarantee**: short/broad name
terms may bypass GIN, and duration/speed bounds remain residual filters. Real writer
load, cancellation and replication behavior require deployment-specific validation.
Integrated API/browser verification remains a separate gate, not implied by compilation.

### Backend cache consistency

Timing, Facilities, and Statistics use the existing `HybridCache` infrastructure
(FusionCache with Redis distributed storage and its packaged backplane). Cache keys,
dependency tags, and old/new identity snapshots are owned by their domain modules;
existing cached value types and lookup-key formats remain unchanged except for
Timing's `LastPassing_v2` key. That correction scopes previous-passing values by
installation and deliberately does not interpret entries stored under the legacy
transponder-only key.

Writers persist first, then invalidate affected dependency tags before exact keys.
This ordering prevents a factory that started with pre-write data from leaving a
persistently stale entry after invalidation; an already-running caller may still
receive the value it read before the commit. Post-commit invalidation uses its own
bounded five-second token, independent of request cancellation. Failures are logged
and propagated because the database write may already have committed; callers must
not treat such an error as proof of rollback. Crash recovery of missed invalidations
and strict cross-replica read-your-writes are not provided.

For the production FusionCache adapter, invalidation uses operation-scoped options:
distributed-cache and backplane operations are awaited synchronously (not launched
in the background), and their exceptions are rethrown. Open distributed-cache or
backplane circuit breakers are surfaced as invalidation failures rather than
successful no-ops. These options apply only to eviction; normal cache reads and
global FusionCache entry/read defaults are unchanged. FusionCache synchronous event
handler execution is enabled so the breaker-state event is observed before the
eviction call can return after a provider skip; the observer callback only performs
atomic state updates and does no I/O, waits, or lock acquisition. This setting
establishes event ordering, not a different read-cache policy. The breaker observer
is registered as a lazy FusionCache plugin, so API startup and build-time OpenAPI
generation do not open a Redis connection. If a durable write has committed and
invalidation fails, the write may already be visible in the database even though
the request reports an error.

Timing writes that update installations now use independent writable snapshots
loaded by persisted ID. Their cached read object is not mutated; the snapshots have
no aliased installation/timing-point navigations, and a missing persisted ID fails
explicitly. Timing-point creation returns an independently reloaded point whether
it was newly created or already existed. Layout processing creates all
requested points before applying fill-only metadata from persisted state, then
save metadata and invalidate the captured identity union once.

Facilities applies its named `Relationships` output-cache policy, tagged
`Facilities.Relationships`, with a 30-second expiry to the same five existing
coursepoint/timingpoint lookup and distance GET routes. Facilities API mutations
evict both its HybridCache relationship tag and HTTP output-cache tag. These are
separate stores: the current output-cache store is process-local, so tag eviction
does not reach other API replicas. Its 30-second expiry is not a total freshness
bound when a response is refilled from a nested application cache. The real-Redis
two-host fixture verified the distinction: a remote host can serve its warm output
until its local 30-second entry expires, after which the nested Redis-backed
relationship lookup observes the remote invalidation; a restarted host also reads
the updated value after the notification window. In the separate missed-backplane
notification characterization, exact-key eviction was observed to fall back to
approximately 60-second memory expiry; reconnecting alone did not refresh the warm
host. Tag invalidation returned current values in three observed runs. This does
not establish a missed-notification guarantee for tags; restart of the stale host
immediately restored a fresh read. The output-cache 30-second setting is therefore
not a bound on nested-cache freshness or on recovery from a missed notification.

Public Statistics visibility is still checked against current database state for
each request, and public results remain `no-store`; these caches do not cache public
discovery or result responses. The WebUI course-point metadata cache migration,
distributed HTTP output storage, durable invalidation recovery, and stronger
cross-replica consistency guarantees remain deferred.

#### Redis propagation characterization

The Timing test project includes a two-host characterization using the production
`AddModuleCache` registration and independent PostgreSQL/Redis resources. To run it,
provide connection strings for disposable test services (the PostgreSQL test creates
and drops its own uniquely named table; Redis keys use unique test namespaces):

```sh
VELOTIME_TEST_REDIS='localhost:6379' \
VELOTIME_TEST_POSTGRES='Host=localhost;Database=velotime_test;Username=test;Password=test' \
dotnet test src/VeloTime.Module.Timing.Test/VeloTime.Module.Timing.Test.csproj \
  --filter FullyQualifiedName~ModuleCacheRedisCharacterizationTests --logger "trx"
```

In the initial propagation baseline, 384 samples had zero failures and a maximum
observed commit-to-correct-read interval of 18.65 ms. The characterization uses a
fixed 250 ms regression deadline, chosen with headroom over that baseline; it is a
test threshold, **not a production freshness SLA**. The production Timing
late-factory regression passed: an in-flight call may return its old value, but a
normal lookup after tag-first/exact-key invalidation returns current data.

The final Tester run reports these results against the current production changes:
real-provider Facilities failure propagation passed in 3/3 repeated runs (distributed
and backplane failures returned HTTP 500 after the database write, while both cache
stores were attempted); an open-breaker case returned HTTP 500 without calling the
provider and still attempted output-store eviction; Timing alias scenarios passed
6/6; layout-handler scenarios 6/6; Facilities output-cache eligibility 5/5; and
Statistics writer-boundary scenarios 3/3. The full Release build completed with
zero errors. Current Release validation reports
Timing API 112 passed and 4 PostgreSQL ownership-event precision cases unchanged
from baseline, Facilities API 21/21, Statistics API 160/160, Workers 110/110, and
domain suites Timing 33/33, Facilities 6/6, Statistics 6/6. The four PostgreSQL
ownership-event differences remain a pre-existing, baseline-identical timestamp
precision issue outside this cache change. These results validate tested fixtures,
not a deployment-wide freshness guarantee.

<p align="right">(<a href="#top">back to top</a>)</p>



### Built Using

* [ASP.NET Core](https://dotnet.microsoft.com/apps/aspnet)
* [EntityFramework Core](https://docs.microsoft.com/en-us/ef/)
* [Blazor](https://dotnet.microsoft.com/apps/aspnet/web-apps/blazor)
* [MudBlazor](https://mudblazor.com/)

<p align="right">(<a href="#top">back to top</a>)</p>

<!-- ROADMAP -->
## Publishing

Pushes to `develop` (the development branch, called `v2` until the 2.1.0
cutover) automatically run the
[Development Release workflow](.github/workflows/development-release.yml). It first
runs the full [CI workflow](.github/workflows/ci.yml) (checks, unit, charts,
PostgreSQL/Valkey integration and the Release publish test) on the pushed commit;
only when that passes does it call the reusable
[Publish workflow](.github/workflows/publish.yml) with the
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
See [release bot setup](docs/release-bot-setup.md). The Development Release
workflow skips pushes made by the release bot (`velotime-release-bot[bot]`), so
publishing does not trigger itself. Packages, images and the `alpha`
tag still use `GITHUB_TOKEN`, which must be allowed to write packages and move
the `alpha` tag.

Pushes to `master` (the promotion PR from `develop`, merged with a merge commit) run the
[Production Release workflow](.github/workflows/production-release.yml): the full
CI, then Publish with no prerelease label, so versionize releases the stable
version (`2.1.0-alpha.N` plus a `feat` commit gives `2.1.0`). It then publishes the
Helm charts for that version to GHCR (chart version = release version, at
`oci://ghcr.io/asbjorjo/charts/velotime`), creates the `v<version>` GitHub Release
marked latest (notes from the release's CHANGELOG sections, plus the prereleases a promotion brings;
the Release Notes workflow rewrites existing releases the same way), and merges `master` back into `develop` so the next alphas build on
the released version. A manual run can set `release_as` to force a version;
versionize refuses one below the current version or one whose tag exists.

The agent projects under [agent/](agent/README.md) (the `VeloTime.Agent` library and
`Agent.Dummy`) are not part of this release: Publish packs and publishes the solution with
`-p:VeloTimeRelease=platform`, which leaves them out. They have their own version
(`<AgentVersion>` in `agent/Directory.Build.props`), CHANGELOG and `agent-v*` tags, released by the
[Agent Release workflow](.github/workflows/agent-release.yml). Development Release calls it after
the platform publish, so a push to `develop` with `feat`/`fix` commits touching `agent/` publishes an
agent alpha; see [agent/README.md](agent/README.md) for stable agent releases.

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
[GitHub Release workflow](.github/workflows/github-release.yml), creating
version-specific releases rather than updating the rolling `alpha` prerelease.
The GitHub Release workflow's compatibility changes must also be present on the
default branch, where GitHub evaluates its `workflow_run` trigger.

### Code reference site

The [Code Reference workflow](.github/workflows/code-reference.yml) turns the C# doc comments into a
website with [docfx](https://dotnet.github.io/docfx/), adds an [HTTP API page](https://asbjorjo.github.io/VeloTimer/api/)
for browsing the endpoints and models of every service, and publishes it to GitHub Pages at
<https://asbjorjo.github.io/VeloTimer/> on every push to `master`, so it describes the latest stable
release. It covers public types only; [docs/reference/](docs/reference/) holds the project list, the
exclusions (migrations, generated clients) and the front page. Pull requests that change that setup
build the site without publishing it.

The HTTP API page ([docs/reference/api/index.html](docs/reference/api/index.html)) shows the OpenAPI documents that the
Release build writes to `api/` with [Scalar](https://github.com/scalar/scalar), pinned in
[docs/reference/package.json](docs/reference/package.json). It is read-only: it sends no requests. Add a new service to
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

## WebUI Backend for Frontend

The independent Profiles service stores signed-in language preferences in its
own schema in the existing `velotimedb` PostgreSQL database. It is separate from
Statistics display-name profiles and Keycloak account linking. Its authenticated API exposes
`GET /api/profiles/me/preferences` and
`PUT /api/profiles/me/preferences/language`; saved values are exactly `en` or
`nb-NO`, and a missing preference is returned as `null` without creating a row.
See [Profiles persistence and deployment](src/Module.Profiles/README.md) for
database, migration ordering, Helm Secret, and API deployment requirements.

`WebUI.Mud` hosts the browser API and owns backend service discovery, aggregation,
Keycloak access, and token refresh. `WebUI.Mud.Client` uses the same service
interfaces, with same-origin HTTP implementations in the browser. Interactive Auto
uses the existing server implementations during prerendering/server execution and
the HTTP implementations when WebAssembly runs. Access and refresh tokens are not
serialized into browser authentication state.

The Helm chart runs the WebUI as `Production` (`webui.environment`): errors go to `/Error` instead of the
developer exception page, and HSTS is sent. A cluster may set `Development` for the access token debug page. TLS ends
at the gateway, so the chart sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` and the WebUI takes the scheme from
`X-Forwarded-Proto`; without it, sign-in redirects would go to `http://`. The domain APIs and processors set no
environment and run as `Production`.

The browser downloads the WebAssembly runtime through `boot-resources.js` (Blazor's `loadBootResource`). During a
rollout, a page from a new pod can ask an old pod for a file that only the new release has. .NET fetches these files
with `force-cache`, so the browser would replay that 404 on every later visit; the script downloads a failed file
again past the browser's cache.

Public reads:

* `GET /api/facilities`
* `GET /api/facilities/{facilityId}/layouts`
* `GET /api/layouts/{layoutId}`
* `GET /api/statistics/best-results?facilityId=...&from=...&to=...`

The `StatisticsTable` component shows one fastest public result per statistics item
(the front page no longer shows its rolling last-30-days table, which was slow on large
histories; Hall of Fame covers best results). Each row includes the statistics profile
name, average speed in km/h, elapsed time, and facility name. Speed and elapsed
seconds display three decimal places; both columns are right-aligned. Hidden profiles and
results without a linked statistics profile are excluded before selecting winners.
Result processing does not currently populate profile links automatically; without
existing public profile links, the table is empty.

The reusable `StatisticsTable` component accepts optional `FacilityId`, `From`, and
`To` parameters. Omit the facility for all facilities and omit time bounds for
all-time results; signed-out visitors may only ask for recent whole days
([contract](api/statistics-public-contract.md#signed-out-callers)). Bounds filter result completion time in UTC, with an inclusive
`From` and exclusive `To`; a supplied range must have `From < To`. Equal durations
are resolved by earliest completion time, then result ID. Items without eligible
results are omitted. The Statistics API exposes the same best-results route and
filters; the WebUI BFF resolves facility names without exposing backend services
to the browser. The table distinguishes loading, empty data, and retryable errors.

### Output caching

The busy public reads are output cached in WebUI (`src/WebUI.Mud/Caching/PublicOutputCache.cs`). The store is
FusionCache's output cache store on a FusionCache instance of its own (`WebUiOutputCache`: memory, the shared Valkey
`cache` connection and the Redis backplane, keys under `velotime:webui:output:`), the same HybridCache stack the
modules use, so every replica reuses a response and the middleware runs concurrent misses for one key once. Each key holds the scheme, host, path, every query value and the
WebUI build, so the old and new release never serve each other's markup during a rollout.

| Policy | Routes | Lifetime | Signed-in requests |
| --- | --- | --- | --- |
| `public-displays` | `/d/{slug}`, `/d/{slug}/b[/{page}]`, `/bff/displays/{slug}/content`, `/bff/displays/{slug}/frame` | 10 s | cached (screens never use the viewer's grants) |
| `public-display-assets` | `/bff/displays/assets/{id}` | 10 min | cached |
| `public-live-statistics` | `/api/statistics/lap-totals`, `/best-results`, `/activity` | 15 s | not cached |
| `public-statistics` | `/api/statistics/hall-of-fame`, `/hall-of-fame/categories`, `/public/discovery` | 60 s | not cached |
| `public-facilities` | `/api/facilities`, `/facilities/visible`, `/facilities/map`, layouts, `/api/maps/basemaps` | 60 s | not cached |

Only GET or HEAD 200 responses without `Set-Cookie` and without an `Authorization` header are stored. Signed-in
visitors bypass the statistics and facility policies because their grants can show facilities anonymous visitors do
not see. Blazor pages are never cached: they vary by the theme, language and sport cookies.

When a display route stores its response it asks Displays for the full content instead of forwarding
`If-None-Match` (a 304 is never stored, and kiosks all send one); the middleware then answers matching kiosks with 304
from the cache. Admin edits and new results therefore reach screens and public pages up to one lifetime later, and
Displays' per-display "last seen" is refreshed at least once per lifetime while any screen polls. Valkey reads and
writes time out after a second, writes run in the background, and after a Valkey or backplane failure FusionCache's
circuit breakers keep the cache on its memory level for 30 s.

### Browser libraries

Browser libraries that WebUI serves (today MapLibre GL JS for the track maps) are npm packages pinned in
[package.json](src/WebUI.Mud.Client/package.json). Building `WebUI.Mud.Client` runs `npm ci` when
`package-lock.json` changes and copies the served files into `wwwroot/lib/` (git-ignored), so every machine that
builds WebUI, CI and release runners included, needs Node.js and npm. Dependabot opens weekly `build(deps)` PRs for
them; to update by hand, run `npm install maplibre-gl@<version>` in that folder and commit both files.

### Design tokens

Colours, fonts and the theme switcher live in the framework-free `VeloTime.Ui.Tokens` library
([src/Ui.Tokens](src/Ui.Tokens/README.md)), so a future display host or a Tizen screen app can share them without
MudBlazor. WebUI's `velotime.css` styles pages and the Components/Ui set with its `--vt-*` custom properties only
(never `--mud-palette-*`), and `VeloTimeTheme` builds the MudBlazor palette from `VeloTimePalette`, which a test keeps
identical to `velotime-tokens.css`. The library is packed and published with the other packages on each release.

The Keycloak sign-in pages use the same tokens through the `velotime` login theme in
[src/Keycloak.Theme](src/Keycloak.Theme/README.md). Each release also pushes `ghcr.io/asbjorjo/velotime-keycloak`,
the Keycloak image with that theme; velotime-infra pins its tag in the Keycloak CR and selects the theme on the realm.
### Session export

Riders download a session as FIT or TCX from its page (coaches too), and can send their own sessions to Strava
([docs/session-export-plan.md](docs/session-export-plan.md), [api/export-contract.md](api/export-contract.md)).
Strava uses its own consent with `activity:write`, owned by the Export service; signing in with Strava through
Keycloak grants nothing here. Account › Security (`/me/account?tab=security`) connects and disconnects Strava, and
the session page (`/me/sessions/{id}`) sends the session and shows the upload status. Skating sessions go up as
skating activities: the FIT file carries the facility's sport, and Strava picks the activity type from it. The BFF builds the FIT file from the rider's own session and the
Export API's worker uploads it within Strava's rate limits.

Strava is offered only when `Export:Strava:ClientId`, `ClientSecret` and `RedirectUri` are set on the Export API
(chart values `module-export-api.strava.*`, or the existing Secret's `Export__Strava__ClientSecret`). Set up:

1. Use the VeloTime Strava app (https://www.strava.com/settings/api), the same one Keycloak uses for Strava sign-in;
   sign-in and export share its athlete limit. The redirect URI is `https://<WebUI host>/export/strava/callback`.
   Strava does not hold the redirect to the Authorization Callback Domain, so that field is informational.
2. The push subscription (deauthorizations and deleted activities) is managed by the Export API in the one
   environment that owns it: production, with `Export:Strava:ManageWebhookSubscription=true` (chart value
   `module-export-api.strava.manageWebhookSubscription`). About 30 s after startup it checks Strava's subscription
   (the app has at most one), creates it at `https://<RedirectUri host>/webhooks/strava/<WebhookVerifyToken>`
   (`Export:Strava:WebhookBaseUrl` overrides the origin), or deletes one that points elsewhere and creates it here,
   retrying with backoff; one replica does it (advisory lock). Leave it off everywhere else, or environments take
   the subscription from each other. Without an owner, revocations are still noticed when a token refresh fails.

   The WebUI forwards `/webhooks/strava/{key}` to the Export API, which answers the check and ignores events whose
   key is not the verify token (Strava does not sign events, so the secret URL is what keeps forged ones out). Traces record the path as
   `/webhooks/strava/{key}`, the WebUI does not log the forwarded request and both hosts turn ASP.NET hosting diagnostics off
   (request-start logs and the RequestPath log scope); keep gateway access logs off for this path too (or redact it). `Export:Strava:WebhookSubscriptionId`
   filters events by subscription only for a subscription made by hand; managed mode ignores it, since a replaced
   subscription gets a new ID.

Riders' Strava tokens are protected with a Data Protection key ring in the `export` schema, and that ring is
encrypted with `Export:KeyRingKey` (32 random bytes in base64, `Export__KeyRingKey` in the Secret, chart value
`module-export-api.keyRingKey`), so a database dump alone reveals no tokens. It is required outside Development;
losing it means riders connect Strava again. The Export API can run several replicas: the upload queue and the Strava rate-limit pause live in the `export` schema
(`export.rate_limit`), so every replica honours a pause another one hit. Locally, put the `Export:Strava:*` values in the
AppHost's user secrets.

Auto-export (riders turn on "Send new sessions automatically" on Account › Security; phase 3 of the plan) needs, on
top of the above:

1. The `velotime-statistics` topic with subscription `export` (rule `RidingSessionChangedV1`), created by the
   topology job from [topology.json](src/MessageBus.Topology/topology.json). The Statistics processor publishes to it
   through its outbox (`statistics` schema), and so does the Statistics API when a rider uploads or deletes a device
   recording (api/device-recording-contract.md), so its Service Bus connection (`module-statistics-api.secrets.MessageBus`,
   or `module-statistics-api.azureIdentity` with Data Sender) needs Send on `velotime-statistics`. Without either the
   Statistics API still starts and stores uploads, but logs a warning at startup and skips these events, so device
   data changes to closed sessions are not sent again automatically.
2. The Keycloak service client `velotime.export.api` with realm role `export-api` (permissions
   `statistics.sessions.export` and `notifications.send`) and Full scope allowed, like the other service clients;
   its secret is `CLIENT_SECRET` on the Export API (`module-export-api.secrets.clientSecret` or the existing Secret),
   or `keycloakIdentity` with a federated client.
3. A Service Bus connection on the Export API with Listen on `velotime-statistics`
   (`ConnectionStrings__MessageBus`, `module-export-api.secrets.MessageBus`) or `azureIdentity`.
4. The Export migration (`export.session_watch` and the new columns) before the new Export API, as usual.

Without a bus connection the switch is hidden and riders send sessions by hand.

### Info screens

`/d/{slug}` renders a facility info screen as one static HTML document (no Blazor circuit, app shell,
cookie banner or cookies), in the display's language and theme, with page 0 inline so it shows without script.
`display.js` (in the design tokens library, served at `/_content/VeloTime.Ui.Tokens/display.js`) polls `GET /bff/displays/{slug}/frame?page={n}` every `refreshSeconds` with `If-None-Match`
and swaps the frame only on 200, rotates pages on their durations, keeps the last content with an "offline since"
marker during outages (retrying with backoff up to 60 s; while offline it rotates only through frames it has
cached), and reloads after a save (`X-Display-Version`), when the frame answers VeloTime's own 404
(`application/problem+json` with `code` `displays.not_found`) and once a night between 03:00 and 04:00 display
time. Any other 404 counts as an outage. Before reloading it probes `GET /d/{slug}` and reloads only on a 200 or
a 402, 403 or 404 carrying `X-VeloTime-Display: 1` (set on the screen document and its message pages); otherwise it keeps the
last content, shows offline and tries again on a later poll, so a proxy error page never replaces the screen. The other anonymous BFF reads are `GET /bff/displays/{slug}/content`
(the Displays content JSON and ETag passed through, 304 on a match) and `GET /bff/displays/assets/{id}` (asset bytes
with the API's ETag, immutable caching, `nosniff` and the asset CSP). WebUI reads Displays without a token through
the `displays-anonymous` client, which does not retry and gives up after 8 s (the screen retries on its own
schedule). An unknown or disabled slug is a plain 404 page that retries every 5 minutes; a
Displays outage on first load is a 503 page that retries after 30 s. See
[docs/info-screens-plan.md](docs/info-screens-plan.md) and the `DisplayFrame` components in
`WebUI.Mud.Client/Components/Displays`; `node --test src/VeloTime.Platform.Test/DisplayScreen.test.mjs` (run in CI)
covers the script's timing rules and its poll, rotation and reload loop.

**Who can open.** Each facility can limit its screens to its own network addresses, to a secret link (`?k={key}`), or to
either (Admin → Info screens → Who can open; stored by Displays, [contract](api/displays-contract.md#screen-access)).
`UseDisplayAccess` checks the screen document, basic screen, content and frame routes, before the output cache, which holds
one copy for every viewer. Refused viewers get a `403` page that shows their address and retries every minute, or a
`403` problem `displays.restricted` for data, on which a running screen reloads onto that page. A change applies within
10 s; while Displays does not answer, the last known rule stays in force, and a screen without a known rule answers 503.
Screen images are not checked. The facility live stream is open to signed-in users (the Facilities map) and to screens that pass this rule.

WebUI takes the visitor's address from the entry the gateway appends to `X-Forwarded-For`, so the forwarded headers
middleware must run exactly once (`UseForwardedHeadersOnce`). Addresses only work where the gateway passes on visitors' own addresses (PROXY protocol from the load balancer, in the
infrastructure repository). Elsewhere every visitor seems to come from the load balancer and an address list shuts all
screens out, so the editor warns when it sees only a private address. The secret link works everywhere.

**Live track map.** A screen with a `trackMap` panel also loads `display-track.js`, which follows the facility live
stream at `GET /bff/facilities/{facilityId}/live?screen={slug}` (server-sent events, for signed-in users and screens) and moves the riders along the track
drawn from the layout outline. WebUI holds one stream per facility and replica to the Statistics API and fans it out
(`FacilityLiveRelay`); the gateway route has no request timeout. `webui.live.maxStreamsPerAddress` limits the streams per
client address and replica; set it only where the gateway sees visitors' own addresses. The layout needs an outline
(Admin → Facilities → layout), and the facility live timing. Design:
[docs/track-map-plan.md](docs/track-map-plan.md#live-track-map-on-an-info-screen); tests:
`node --test src/VeloTime.Platform.Test/DisplayTrack.test.mjs`.

**Basic screens.** Kiosk browsers that do not run JavaScript use `/d/{slug}/b`: the server renders one page
as a complete document with no `<script>` and a `<meta http-equiv="refresh">` to the next page,
`/d/{slug}/b/{page}` (page 0 is `/d/{slug}/b`; pages 0–19 as for frames, wrapping around the
page count, 400 outside that range). Each page shows for its own duration when the display has several pages, else the
page reloads itself after `refreshSeconds`; every reload fetches fresh data. The clock shows the render time (HH:mm,
it does not tick) and "Updated" the composition time. Headers, CSP, `no-cache`, the `X-VeloTime-Display` marker and
the absence of cookies match the script screen; the 404 and 503 pages of a basic URL refresh back to
`/d/{slug}/b`. There is no offline marker: a failed reload shows whatever the browser shows, as v1 did. For
engines without container queries, every container-unit size in `velotime-display.css` (src/Ui.Tokens) is preceded by the same value in
viewport units (the screen document's frame is the viewport), custom properties and `var()` declarations take
container units only under `@supports (width: 1cqmin)`, and portrait screens stack columns with a
`@media (max-aspect-ratio: 999/1000)` rule scoped to `.vt-display-screen`; the admin preview keeps container units.
Screen addresses are short because TVs have clumsy on-screen keyboards. The earlier addresses `/display/{slug}`,
`/display/{slug}/basic` and `/display/{slug}/basic/{page}` answer a 302 redirect (query string kept, not permanent so a rollback cannot strand a TV) to the
short ones, so screens set up before the change keep working.
The editor's General tab shows the basic address with a copy button and an "Open basic screen" link, and the list's
row actions can open it.

Admins with the `Displays.Admin` policy (`displays.manage` on the platform, see [Access control](#access-control)) manage screens under
**Info screens** in the admin rail. `/admin/displays` lists every screen with its address, facility, page count,
on/off state and last seen time (browser-local; "Online" within two minutes), filtered by facility and text, with
actions to edit, open the screen, duplicate (the copy starts turned off) and delete. `/admin/displays/{id}` edits
one screen in tabs (General, Header and footer, Pages with a panel drawer per slot, Images) and saves the whole draft
in one `PUT` with its version: a version conflict offers to reload the other admin's version or keep the draft and
save over it, and API validation errors show at the fields and in a summary. Images (PNG, JPEG, WebP, SVG up to
1 MB) are shared by all screens; an image in use cannot be deleted, and the editor lists the screens that use it.
Beside the tabs (below them on narrow screens) a live preview renders the unsaved draft with the screen's own
`DisplayFrame` in a box of the chosen resolution's aspect ratio (1920×1080 by default, 1280×720, 1366×768,
3840×2160, 1080×1920 portrait, 1024×768 or custom), composed by the Displays preview endpoint about half a second
after each change, with page stepping and an "Open screen" link. In WebAssembly rendering, Norwegian screen text in
the preview may fall back to English (the browser loads resources for the admin's own language only); the screen
itself always renders on the server. WebAssembly reaches the Displays admin API through the cookie-authenticated
BFF routes under `/api/admin/displays` (same paths and bodies as the API, antiforgery on writes, `no-store`, problem
`code`, `errors` and `displays` passed through); server rendering calls the API directly with the user's token.

**Dev seeds.** Bootstrap (AppHost `seed`, or the `velotime` chart with `bootstrap.enabled`, which runs it as a hook after all
schema migrations) adds three enabled Norwegian screens for Sola Arena in `Europe/Oslo` that recreate the v1 screens,
each only when its slug is absent, so admin edits survive later runs:
`/d/sola-laps` shows the 35 latest Lap results (time and speed);
`/d/sola-records` rotates five pages every 12 s (all time, today, this month, season and previous season), each
with the top 5 for Lap, 200m and 4000m and the top 3 lap totals ("Rundejeger"; v1's 3000m table does not fit the four
panel slots); and `/d/sola-lap-challenge` shows the top 24 lap totals in two columns, like v1's Sola 300, over
a custom period for the Christmas window, 24–31 December in Oslo (from 24 December 00:00 to 1 January 00:00): this
year's from July, last year's before July. The screen shows zeros until the window opens; an admin can change the
period in the editor.

### Hall of Fame

The anonymous `/hall-of-fame` page, linked in navigation, has six fixed tabs:
Lap, 200m, 1000m, 3000m, 4000m, and Lap count. Rankings are all-time and global
by default; the facility selector filters entries before ranking. Tab and facility
selection are stored in the URL, so refresh, bookmarks, and browser history restore
the view (for example `/hall-of-fame?tab=1000m`). Repeated component parameter
updates for the same URL reuse the in-flight or displayed result instead of
issuing duplicate leaderboard requests; Retry explicitly reloads that view.

Timed tables show up to ten public profiles, with one personal best per profile
across linked transponders and configurations. Rows contain profile name, time,
speed, and the winning result's facility. Only valid entries linked to currently
public profiles qualify. Equal durations use earliest completion, then entry ID.

Gender and Age group selectors narrow every tab to riders who set those details
under Account → Privacy (`/hall-of-fame?gender=Female&ageGroup=40-49`). An age
group counts each result at the rider's race age in the year it was ridden; see
[docs/ranking-groups-plan.md](docs/ranking-groups-plan.md).

Lap count aggregates valid completed **Lap statistics entries**, not raw passings
or overlapping distance-event results. Rows show profile name, lap count, and
total distance, without facility names. Distance is count multiplied by the
**current** Lap definition's distance; changing that definition changes displayed
historical totals. Equal counts have a stable internal profile-identity tie-break.
All tables stop at ten rows, even for ties.

Fixed table headers and ten reserved rows use MudSkeleton while loading to
minimize layout shifts, including when fewer results arrive. Loading, no eligible
results, missing definitions, and retryable errors are distinct states.
The existing item names `Lap`, `200m`, `1000m`, `3000m`, and `4000m` define the
categories; there is no Hall of Fame administration editor.

The Statistics API and browser BFF expose
`GET /api/statistics/hall-of-fame?category=lap&facilityId=...`, with `category`
one of `lap`, `200m`, `1000m`, `3000m`, `4000m`, or `laps`.
Facility is optional. The new API uses metres and metres per second; the UI
formats values using locale and display preferences. Existing statistics endpoints
retain their contracts. See the [public API contract](api/statistics-public-contract.md).

The Today page ranks today's public riders by lap count or distance through the anonymous BFF route
`GET /api/statistics/lap-totals?from=...&facilityId=...&measure=laps|distance&limit=...`
(facility optional), which forwards to the Statistics lap-totals query for that facility or
`/api/statistics/public/lap-totals` across all facilities. Today's best results and activity summary are also read with
an open end. Windows running up to now are reused for `Statistics:PublicLiveTotalsCacheSeconds` (default 15) by lap
totals, best results and activity, so every open Today page shares one query per interval. The BFF also caches the
statistics item distances it uses to order best results (30 s, evicted by definition edits).

Cookie-authenticated operations:

* `GET /api/facilities/{facilityId}/installations`
* `GET /api/timing/installations` and `GET /api/timing/installations/{id}`
* `PUT /api/timing/installations/{id}` with an `InstallationView` JSON body
* `GET /api/profile/username` and `GET /api/profile/accounts`
* `POST /api/profile/accounts/{provider}/link` with a JSON string containing a local
  or same-origin redirect URI
* `DELETE /api/profile/accounts/{provider}`

API authentication failures return HTTP 401/403 instead of HTML login redirects.
Login, logout, password changes, and provider challenges remain full-page
`/authentication/...` operations. Before a browser mutation, the HTTP handler
fetches `GET /api/antiforgery`, then sends its JSON string token in `X-CSRF-TOKEN`.
Mutations without a valid token are rejected. BFF responses are marked `no-store`.
For upstream mutations that require no response body, the BFF accepts any HTTP
200–299 status while preserving its existing browser-facing response codes.
Calls requiring a DTO still require a valid response body. Non-success responses
continue through the existing error handling.

Run the application through the Aspire AppHost for service discovery and its
Redis, Keycloak, and domain API dependencies. Focused boundary tests run with:

```sh
dotnet test src/VeloTime.Platform.Test/VeloTime.Platform.Test.csproj --filter FullyQualifiedName~WebUiBffTests
```

## Administration

The personal and administrative transponder tables use server-side pagination of
ownership rows (not distinct transponders). Pages default to 10 rows, with 10/25/50
available in the UI and a server maximum of 100. Include history is enabled by
default; disabling it retains current ownerships and genuinely unassigned
administrative transponders. Search and history changes restart at the first page.
The add-ownership transponder selector is a search field (see below).

Administration pages never ask for or show database UUIDs; they stay only in URLs
and selected values. Transponders are picked from a search field that matches
label, printed code (e.g. `HT-24422`), system ID, or current or past owner
Statistics profile name, and shows label, code, type and current owner for each
match (10 per search; refine the text for more). Users are shown by Statistics
profile name. The BFF routes behind this are `GET /api/admin/lookups/transponders`,
`POST /api/admin/lookups/transponders/resolve`, and
`POST /api/admin/lookups/users/resolve`, open to every administrator role (the
`Administration.References` policy). They use Timing `GET /api/timing/transponders/lookup`
(repeatable `ownerId` matches) and `POST /api/timing/transponders/resolve`, and the
Statistics owner-profile search and resolve routes, which need the
`Transponder.Status.Admin` policy (`transponders.view` on the platform); other
administrators see users without names. Owner names come from Statistics only, so
they need no Keycloak directory permissions.

**Breaking API change:** the Timing `GET /api/timing/transponders` and
`GET /api/timing/my/transponders` endpoints, and the corresponding WebUI BFF
`GET /api/admin/timing/transponders` and `GET /api/transponders` routes, return
`{ items: [{ transponder, ownership }], totalCount }` rather than an array of
transponders. They accept zero-based `page`, `pageSize`, `search`, and
`includeHistory` parameters. Each row contains at most one ownership;
`transponder.ownerships` is empty. The total counts matching ownership rows before
paging. Invalid page sizes or offsets return HTTP 400; out-of-range pages are empty.

The WebUI search box preserves case-insensitive label, system-ID, and displayed
owner-name matching, including one-character queries and fallback names.
For nonempty searches the BFF streams compact candidate metadata and resolves
owner identities in bounded server-side batches before requesting the matching
database page. Broad owner-name searches can therefore be slower, but no complete
transponder/ownership graph is loaded upfront. Ordinary paging resolves only the
displayed owners and computes administrative LastSeen only for the current page.
Direct Timing list searches match labels and system IDs; the BFF composes owner
names without sharing databases between services.

The administration screens replace the previous admin pages and share the existing
Interactive Auto/BFF infrastructure. Navigation and direct URLs enforce module roles.

* `/admin/facilities` manages facilities; each facility links to its course layouts.
  The layout editor manages named coursepoints, ordered connected segments, lengths
  in metres, reuse of points within a facility, and timing-point links.
* `/admin/timing/installations` manages installations and their facility assignments.
  Each installation includes timing-point management and a coursepoint selector.
  The previous `/admin/installations` URLs remain aliases. Observed hardware identity
  and recorded passings are protected from incompatible edits.
* `/admin/statistics/items` and `/admin/statistics/configurations` manage statistics
  items, Simple coursepoint configurations, and Multi repetition configurations.
  Definitions with dependencies cannot be deleted. Recorded results prevent changes
  to timing semantics; create a new definition instead. Descriptive edits are allowed.
  The page reads `/api/admin/statistics/configuration-views`: each configuration with its
  facility, layout and coursepoint names, resolved by the BFF from Facilities layout data
  cached under the Facilities relationships tag.
* `/transponders` lets a signed-in user register a MyLaps X2 code, list their own
  ownership periods, end an active period, or permanently delete a selected period.
  Registration has an editable start date (today by default) and an optional end
  date. These are browser-local calendar days: the entire end day is included,
  including across daylight-saving changes. A blank end means no expiry.
  The read-only owner label uses the signed-in user's Statistics profile name,
  including their own private profile. Keycloak names are never returned by the
  personal owner-name endpoint.
* `/admin/timing/transponders` lets timing administrators register transponders, edit
  their labels, delete unused transponders, and create, edit, end, or delete anyone's
  ownership periods. Owners are selected by Statistics profile name or Keycloak
  first/last name rather than by entering a UUID. Administrator labels show both
  names, including private Statistics profiles; user IDs are not shown. Ownership editor timestamps
  are UTC. Registration uses the same local calendar dates as personal registration
  and requires selecting an owner. Deleting a transponder is blocked by ownership,
  passings, or statistics.

Registering an already-owned transponder updates overlapping periods for that owner
instead of duplicating them. Extending coverage is allowed if no other owner's period
conflicts. Shortening coverage requires confirmation showing the existing and proposed
dates; cancelling keeps the existing ownership unchanged. If ownership changes while
the confirmation is open, it must be reviewed again. Separate periods are retained as
history. Personal registration always assigns the authenticated user; only timing
administrators can select another owner.

Owner search starts after two characters and returns up to 20 results per page,
with **Load more owners** for additional matches. Select an actual search result;
typed text alone does not choose an owner. `No statistics profile` means a user
has not created a Statistics profile and does not block registration.
`User unavailable` marks a historical owner whose Keycloak account was deleted;
the ownership is retained and can be edited without reassigning it. Dependency
outages and insufficient permissions produce an explicit retryable error instead
of being displayed as missing profiles or users.

All relationship selections are validated again by the owning API. Facilities,
layouts, installations, timing points, and statistics definitions cannot be deleted
while dependent records remain. Cross-module dependency checks use authenticated
HTTP, never another module's database. If a required service is unavailable, the
operation fails closed. These preflight checks are not a distributed transaction;
local transactions and database constraints protect local invariants.

Coursepoints may be shared between layouts in the same facility. Timing links must
remain within that facility, and a timing point can link to only one coursepoint.
Layout geometry used by statistics definitions or recorded samples cannot be changed;
create a new layout instead. Relationship cache entries are invalidated after edits.
Layout or timing-point saves that succeed before a separate link operation fails
report the partial save explicitly and retain the saved ID for retry.

#### Facility subscriptions

Platform admins switch each facility's paid features, **Website** and **Info screens**, on or off from the
Subscription action on the admin Facilities page, with an optional last day and a note; the list shows both as
status chips, and facility admins can read but not change them. Info screens need Website. Agents keep sending
passings while a feature is off. See [api/facility-subscription-contract.md](api/facility-subscription-contract.md)
and [docs/facility-subscription-plan.md](docs/facility-subscription-plan.md). After deploying phase 1 every existing
facility has both features on; new facilities start with both off.

While Website is off, Statistics hides the facility's results, sessions, Hall of fame rows and live timing from
everyone but platform admins (reads of that facility answer `402` with problem code
`facility.subscription_inactive`), and rider pickers leave the facility out; facility admin pages keep working and show a
banner. Statistics API reads the snapshot through the Facilities API (`module-facilities-api`, already configured), so
deploy Facilities before Statistics API. If Facilities is down, Statistics keeps its last snapshot; a freshly started
Statistics API that never read one hides every facility until Facilities answers.

While Info screens (or Website) is off, the facility's screens show a "Screen not active" page (`402`) with no data and
check back every minute or so, so they come back by themselves when it is switched on; the editor's preview still
works and shows a banner. Displays reads the same snapshot through the Facilities API it already uses; while no
snapshot was ever read, screens show the usual "unavailable" page and retry.

#### Access control

Keycloak handles sign-in only. Who may do what comes from the Access module (`Module.Access`, schema `access`;
see [docs/access-control-plan.md](docs/access-control-plan.md) and [api/access-contract.md](api/access-contract.md)).
A grant gives one user one role on one object: the platform, a facility or a rider. The fixed role catalogue is
`platform-admin`, `statistics-definitions-admin` (platform), `facility-admin`, `facility-display-admin`,
`facility-timing-viewer` (facility) and `coach` (rider). Roles expand to permissions such as `displays.manage` or
`transponders.view`; services check permissions, never role names.

Every API, BFF route, page and navigation entry uses the named policies in `AccessPolicies`
(`Module.Access.Interface`), shared by the servers and the WebAssembly client. A service builds the caller's
snapshot from two parts: the realm roles in the token (`velotime-admin` is the break-glass platform admin;
the service role `statistics-processor` maps to platform permissions) and the
caller's grants, fetched from Access `GET /api/access/me/snapshot` with the caller's own token. The grant part is
cached for 30 seconds in the shared module cache (key `velotime:access:snapshot:v1:{userId}`); Access removes the
key when a user's grants change and the Redis backplane evicts it on every replica. If Access is unreachable and
nothing is cached, protected routes fail closed with 503. The WebUI adds the snapshot to the signed-in user as
`velotime_access` claims so the browser shows the same navigation; servers always re-check.

The WebUI reads Keycloak's user directory (owner names, grant by email) with its own service account, client
`velotime.webui.directory` with realm role `velotime-user-directory` (realm-management `view-users` and
`query-users`). Set its secret as `USER_DIRECTORY_CLIENT_SECRET` on the WebUI; the BFF checks `AccessPolicies`
before every lookup, so administrators need no Keycloak roles.

Phase 2 opens the facility pages ([api/access-contract.md](api/access-contract.md#facility-scope-phase-2)). The
*Anywhere* policies (`Facilities.Admin`, `Displays.Admin`, `CoursePointTimingLink.Write`, `Access.Admin`,
`Timing.Installations.Admin`, `Timing.View`, `Transponders.Seen`, `Statistics.Entries.Moderate`) are entry gates:
a grant on any facility opens the page, and every API then checks the facility of the object and filters lists to
permitted facilities. The admin rail, the admin home and every facility picker show only what the user may use:
a `facility-admin` sees their facility's installations, loop health, transponders seen, layouts, displays, entry
moderation and access; a `facility-display-admin` sees displays; a `facility-timing-viewer` sees loop health and
transponders seen (read-only). Creating or deleting a facility or an installation, unassigned installations, the
transponder register, ownerships, statistics definitions, recompute and notices stay platform-only. A refused
object check is shown as "You do not have permission". Facility moderators see private riders' entries as
"Private rider". `/admin/access` lists
and revokes grants, grants a role to an exact email address (platform admins only) and creates single-use invite
links (`/invite/{token}`, valid for seven days). A facility admin manages access on their own facility; the last
facility admin can only be removed by a platform admin. Granting by email looks the account up in Keycloak with
the signed-in admin's delegated token, so it needs the read-only `query-users`/`view-users` client roles described
below (the `velotime-admin` composite has them); admins without them use invite links. A grant by email records
the account's first and last name (else its username) as the holder name, which `/admin/access` shows when the
holder has no Statistics profile name. The audit of an object's grants and invites (granted, revoked, left, invite
created, revoked or accepted; newest first) is served to the same managers by Access `GET /api/access/audit` and the
BFF `GET /api/admin/access/audit` ([api/access-contract.md](api/access-contract.md#audit)), shown as "Access history" on
`/admin/access`; a rider sees their own coach history under Account → Privacy through `GET /api/access/me/coach-history`.

Phase 3 adds coaches ([api/access-contract.md](api/access-contract.md#coach-access-phase-3)). A rider manages them
under Account → Privacy (`/profile?tab=privacy`): "Coaches" lists live coach grants by the name recorded when the
coach accepted ("Unknown coach" for older grants) with their start and optional end date, removes a coach after a
confirmation, and "Invite a coach" creates a single-use `/invite/{token}` link (seven days, optional end date for
the access) shown once with a copy button; open invites can be withdrawn. "Riders I coach" on the same tab lists the
riders the user coaches, links to their sessions and offers "Stop coaching". On My sessions, a user who coaches at
least one rider gets a "Showing" switcher (Me or a coached rider, by Statistics profile name, else "Rider"); the
rider is kept in the URL (`/sessions?rider={id}`, `/sessions/{id}?rider={id}`) and the same list, detail and charts
are shown read-only, without the session item selection. The pages read through the BFF routes
`/api/riders/{riderId}/…`, and Statistics refuses anyone who is not the rider or their coach, platform admins
included (shown as "You do not have coach access to this rider"). For testing, a platform admin can make themselves
coach of any rider on `/admin/access` ("Coach a rider"), without an invite; the rider sees and can remove it. An accepted coach invite continues to that
rider's sessions.

Phase 4 closes the remaining anonymous Timing reads ([api/access-contract.md](api/access-contract.md#timing-reads-and-removed-routes)).
`GET /api/timing/installations`, `GET /api/timing/installations/{id}` and
`GET /api/timing/installations/{id}/facility-assignments` need any authenticated caller (no policy): the WebUI calls
them with the signed-in user's token behind its authenticated BFF routes, and the Statistics processor with its
service-account token. The unused `GET /api/timing/agents` routes and the raw sample lists (Timing
`GET /api/timing/sample`, Statistics `GET /api/statistics/sample`, the BFF `GET /api/statistics/samples` and the
`/admin/timing/samples` page) are removed. Rider-session samples and entry contributions are separate and unchanged.

The old human realm roles `facilities-admin`, `timing-admin`, `statistics-admin` and `displays-admin` no longer
grant anything. After deploying, give existing administrators a `platform-admin` (or narrower) grant from
`/admin/access` while signed in with `velotime-admin`, then remove the old roles from Keycloak.

Statistics profile mutations (`POST /api/statistics/profiles` and
`PUT`/`DELETE /api/statistics/profiles/{userId}`) require the `Statistics.Admin`
policy (`statistics.definitions.manage` on the platform). A `Statistics.Write` scope alone no longer grants write access.
Profile reads keep private profile names private. `GET /api/statistics/profiles` returns public profiles plus the
caller's own; platform holders of `statistics.definitions.manage` (including `velotime-admin`) and service accounts get every profile. `GET /api/statistics/profiles/{userId}` answers
404 for a private profile unless the caller is its owner, a coach of that rider (`rider.view` on the rider), a
platform `statistics.definitions.manage` holder or a service account. Any signed-in caller can resolve public names
in bulk with `POST /api/statistics/profiles/public-names` (`ResolvePublicProfileNames`, body `{ userIds }`, at most
200 ids): it returns `[{ userId, profileName }]` for public profiles only and leaves everyone else out.
Administrative provisioning can use `POST /api/statistics/profiles/ensure`
(`EnsureStatsProfile`) with the existing create-profile request shape. It returns
`201 Created` with a profile Location header when it creates a missing profile, or
`200 OK` with the saved profile **unchanged** when one already exists. The requested
name and privacy are creation defaults only. Both ensure and ordinary profile
creation serialize with Statistics processor fallback creation using the same
per-user PostgreSQL transaction lock. Ordinary POST creation still returns `409`
for an existing profile; explicit PUT updates remain available to administrators.
Creation and ensure reject an empty user ID or blank profile name.

For a new realm, the checked-in import declares these roles and includes realm roles
in the WebUI ID token. Existing Keycloak realms are not updated by editing the import:
create the roles, add the WebUI realm-role mapper to ID/access tokens, assign the
appropriate role to administrators, then sign out and sign in again. No admin API
credentials are sent to the browser.

Transponder owner search additionally uses the signed-in administrator's delegated
access token against the Keycloak Admin API; no service-account secret is needed.
The development realm makes `velotime-admin` (the only human realm role besides
`velotime-user`; per-module administration is granted on the Access page) a composite role
with the **realm-management** client roles `query-users` and `view-users` only.
For existing/production realms, add those same read-only composite roles. Do not
grant `manage-users` or broader realm administration for this feature.
Ensure the WebUI token scope includes those client roles in
`resource_access.realm-management.roles` and resolves the `realm-management`
audience (the checked-in realm uses the client-role and audience-resolve mappers
and full scope on `velotime.webui`). If client scope is restricted in production,
explicitly include these read-only roles. Sign out and sign in after changing
role/scope assignments. Name lookup failures with 403 indicate that these
permissions or token scope need checking; the application does not silently
fall back to raw UUIDs.

### Transponders seen here

`/admin/timing/transponders-seen` (policy `Transponders.Seen`, `transponders.view` on a facility) lists the
transponders read at a facility's timing loops in the last 24 hours, 7 or 30 days: printed code and label, type,
last seen (browser-local time), passings, low-strength and low-hits counts, and last/mean strength and hits. The
facility picker offers only facilities where the user holds `transponders.view`. The page is read-only. The BFF
route `GET /api/admin/timing/facilities/{facilityId}/transponders-seen?days=7` calls Timing
`ListTranspondersSeenAtFacility` and composes owners on the server: the owner's Statistics profile name when the
profile is public, otherwise "Private rider" (`ownerPrivate`). The owner's user id and email are never sent to the
browser (docs/access-control-plan.md decision 4). Owner names are resolved with the user's token in batches of 200
(`POST /api/statistics/profiles/public-names`, public profiles only); owners it does not return, and every owner of a
batch that fails, are shown as private.

### Transponder Status

Click a transponder label in the personal or administrative list, or a transponder
ID in sample results, to open `/transponders/{id}`. The read-only status page shows
the editable label separately from the hardware code and system ID, ownership
history, and the last recorded sighting. Locations identify the facility,
installation, and timing point; timestamps are UTC. An installation without a
linked facility is explicitly marked **Unassigned facility**.

Holders of `Transponder.Status.Admin` (`transponders.view` on the platform) can inspect any transponder and its complete ownership
history, including Statistics profile and Keycloak owner names. Other signed-in users
must currently own the transponder. They see only their own ownership periods and
sightings within those periods, including previous periods when they owned it.
Ownership starts are inclusive and ends exclusive. Every refresh or page request
checks access again; former and future owners cannot use this page. Historical-only
personal list entries remain plain text unless the viewer has administrator access.
The existing Timing administration pages, owner search, and mutation permissions
are unchanged. Only bounded read-only owner-name resolution is available to the
additional administrator roles. Existing Keycloak realms must receive the read-only
composite-role updates described above, followed by a fresh sign-in.

Battery, signal-strength, and hit-count warnings are separate hardware-reported
flags. The page lists every flagged passing in the last seven days, newest first,
with its exact time and location; a passing may have multiple warnings. Summary
indicators cover the entire visible window, not just the current page. Ownership
history and warnings have independent pagination. **No warnings reported** is not
a health guarantee. Older sightings still determine last seen, while future-dated
sightings do not contribute to current status.

The authenticated Timing endpoint is
`GET /api/timing/transponder-status/{id}`; the same-origin WebUI BFF route is
`GET /api/transponder-status/{id}`. Both accept zero-based `ownershipPage`,
`warningPage`, and `pageSize` (default 10, maximum 100). The Timing response includes
identity, the latest visible sighting, the warning window, three warning indicators,
`ownerships`/`ownershipCount`, and `warnings`/`warningCount`. Low battery and low
hits show when any visible passing in the warning window carries the flag. Low
signal strength shows only when at least 5% of the visible passings in the warning
window carry the flag, so a few weak reads do not mark a healthy transponder. The BFF additionally
resolves facility names. Private responses are not cached. Missing or inaccessible
transponders return 404 for signed-in non-admins; invalid user subjects return 403.
Name lookup failures are explicitly retryable and do not hide already loaded status.

Concrete hardware agents must upgrade their `VeloTime.Agent` dependency and populate
`LowBattery`, `LowStrength`, and `LowHits` on each passing. Hardware decides what is
low; no numeric thresholds are introduced here. Forwarding preserves the passing
timestamp and loop, so warning locations are exact. Apply the new agent
`AddPassingLowHits` EF migration before using the upgraded agent passing store.
The Timing database already contains all three flags and needs no new migration.
The additive event properties preserve the existing passing constructor and
deconstruction; older event payloads remain readable with absent flags false.
Previously dropped warnings cannot be backfilled. The unused
`TransponderStatusEvent` has been removed; warnings travel only on passings.

Agents may also send the numeric `Strength` and `Hits` of each passing and, on
`LoopStatusV1`, the optional `LoopTriggers`, `DecoderTemperature` (kelvin),
`InputVoltage` (volt), `TimeSynchronised`, `SatellitesInUse`, `DecoderId`, and
`NoiseSharesStrengthScale`. All are optional and absent values stay null; which
ones an agent fills, its status cadence, and whether its noise and strength share a
scale are for each agent implementer to settle. Noise and strength are in the
decoder's own units. Apply the agent `AddPassingStrengthAndHits` EF migration
before storing strength and hits in the agent passing store. See
[docs/loop-health-plan.md](docs/loop-health-plan.md).

Agents with a temperature, humidity or pressure sensor at the track register an
`IAtmosphericSensor` (`VeloTime.Agent.Atmosphere`); the library reads it every
`Agent:AtmosphericSensor:Interval` (default one minute, 10 seconds to 10 minutes; set in
Admin under the agent's library settings, applied without a restart; other values run at the nearest limit, and above two minutes an
agent that sends only readings shows as Idle between them) and sends `AtmosphericReadingV1`
on the `infrastructure` subscription. The Timing processor forwards readings from
registered agents to the Conditions API as `FacilityAtmosphericReadingV1` on
`velotime-timing` (subscription `conditions`), with the installation's facility at the
reading's time. The Conditions API needs a Service Bus connection (Listen on
`velotime-timing`, or its Azure identity) to consume them; without one, conditions
come from MET only. Run the topology job before agents send readings. See
[api/conditions-contract.md](api/conditions-contract.md#facility-sensors).

Loop status travels as `LoopStatusV1` (formerly `LoopStatusEvent`). Agents and the
Timing processor must be upgraded together, and the `infrastructure` subscription
rule on `velotime-agent` is renamed to match; status samples sent under the old
name are not consumed.

Timing stores every loop status sample in `timing.loop_status` (one row per
timing point and decoder time, so redelivery and replay insert nothing) and keeps
5-minute aggregates in `timing.loop_status_rollup`, updated in the same
transaction as each new sample. Raw samples are kept indefinitely; the rollup can
be rebuilt from them. Passings, rejected passings, and conflicts carry the
nullable `strength` and `hits`, and a changed strength or hit count for a known
passing is a conflict like any other payload change. Installation `LastSeen`
advances only in steps of at least `Timing:LastSeenResolution` (default
`00:00:30`), so frequent status samples do not rewrite the installation row or
churn its cache entry. Passings, loop status and valid atmospheric readings advance it.

The `velotime-web` client scope is a default scope in the checked-in realm import. It
adds the application URL audience and user subject required by the domain APIs, as
well as the realm-role claims used by the WebUI. The scope does not grant
administrator roles or bypass ownership checks. Existing realms need the scope
assigned to clients and users must sign out and back in after scope assignments
change so newly issued tokens contain the claims.

### Agent Messaging and Outage Recovery

Concrete hardware agents live outside this solution and use
[ConfigureAgent()](agent/src/Agent/HostingExtensions.cs) and
[MessagingService](agent/src/Agent/Service/MessagingService.cs). `Agent.Dummy` is only a
local simulator. Keep `VELOTIME_AGENT` set: outbound events retain the `AgentId`
and `MessageName` headers, existing topics, and session correlation (agent ID for
configuration/status, transponder type and ID for passings).

A successful `MessagingService` call means **durable acceptance in AgentDb**, not
Service Bus delivery. Each call publishes individual events into the PostgreSQL
outbox in one transaction; passing row inserts share that transaction. Database,
serialization, and cancellation failures propagate and roll back the call. Empty
batches do nothing. Passing IDs are deduplicated within each batch and checked
against storage on every call; existing rows are never overwritten or re-enqueued.
Use a DI scope per operation and do not call a scoped service concurrently.

Delivery is **at least once**, in the background, and pending events resume after
restart. Consumers must tolerate duplicate delivery; acceptance does not guarantee
exactly-once processing. The outbox maintains sequence: each poll locks the oldest
pending events (`MessageBus:OutboxPollBatchSize`, default 100, at most 100) in
timestamp order and sends them as Service Bus batches. The bulk send stops at the
first failed batch and only the delivered prefix is marked sent, so the failed event
and every later one stay pending and a later event cannot overtake a failed oldest
event. Set the batch size to 1 for one send per event. The limit of 100 is one
Service Bus bulk chunk: SlimMessageBus sends a larger poll in several chunks and keeps
going after a failed chunk, which would break the order. Batches mix sessions, which
needs non-partitioned topics (the topology job does not enable partitioning). Delivery attempts use
`int.MaxValue` rather than the three-attempt default. A permanent transport error
or an unresolvable event type blocks the backlog with logged errors, rather than
dropping or quarantining the event; operators must repair the underlying cause.
This orders outbox dispatch, not processing across independent Service Bus sessions.

Idle polling defaults to five seconds. Set `MessageBus:OutboxPollIdleSleep`
(environment variable `VELOTIME_MessageBus__OutboxPollIdleSleep`, e.g. `00:00:05`)
to a positive duration. Azure SDK sends use exponential retries with two retries,
one-second initial delay, five-second maximum delay, and a ten-second timeout per
try. These bounded transport attempts run in the background, not hardware callbacks.
Delivered messages are deleted every ten minutes once they are an hour old (in batches of 1,000 until none are left); pending messages are kept.
Monitor PostgreSQL disk capacity and error logs during prolonged outages.

The agent reports its outbox on the `VeloTime.Agent` meter, with the same instrument
names as the server outboxes and the tag `outbox=agent`:
`velotime.messaging.outbox.pending`, `.oldest_age` (s) and `.aborted` (sampled from
AgentDb every `MessageBus:OutboxSampleInterval`, default 15 s),
`velotime.messaging.outbox.enqueued` (by `message_type`), `.sent`, `.send_failures`,
`.dispatch.size` (messages per poll) and `.dispatch.duration` (s, lock to outcome,
by `outcome`). Under track traffic, compare the enqueue and send rates: a pending
count that grows while sends succeed means delivery is too slow; a growing oldest age
with `send_failures` rising means delivery is blocked. See
[statistics-operations-runbook.md](docs/statistics-operations-runbook.md#signals).

Inspect the backlog in the AgentDb database (`ConnectionStrings__AgentDb`):

```sql
SELECT id, timestamp, message_type, delivery_attempt, delivery_complete, delivery_aborted
FROM agent.smb_outbox
WHERE NOT delivery_complete
ORDER BY timestamp;
```

**Upgrade:** bump the external concrete agent dependency to
`VeloTime.Agent` **2.1.0-alpha.25** or later and deploy it with persistent AgentDb
storage and the existing migrations. No new schema migration or event contract is
required for this fix. Previously bypassed collection events cannot be recovered
from the outbox; inspect any rows already marked `delivery_aborted` by older
versions, since this upgrade does not automatically reset them. Concrete agents
must still guard hardware SDK callbacks against propagated local persistence,
serialization, cancellation, and hardware failures, retaining data for retry rather
than treating a failed enqueue as successful. Do not directly publish event
collections via `IMessageBus`: SlimMessageBus 3.4 bulk publishing bypasses the outbox.
Existing public service methods remain available; cancellation-token overloads are
additive.

Agent outbox integration tests create/drop isolated PostgreSQL databases. Set
`VELOTIME_TEST_OUTBOX_POSTGRES` to a test connection with those privileges and run:

```sh
OIDC_AUDIENCE=https://build.invalid dotnet test src/VeloTime.Workers.Test --filter FullyQualifiedName~AgentOutboxTests
```

### Agent Control and Capability Reports

Commands to agents (`PauseAgentCommand`, `ResumeAgentCommand`,
`ReportCapabilitiesCommandV1`, and `ReplayPassingsCommandV1`) travel on
the `velotime-agent-control` topic, separate from the hardware traffic on
`velotime-agent`. The topology job declares the topic only. Each agent has its own
subscription, named after its agent ID, with one rule (`default`): a correlation filter
on the `AgentId` application property. Timing publishes commands through its outbox
with `AgentId` set and a 15-minute Service Bus time to live, so an agent that is
offline longer does not act on stale commands.

The live Timing processor owns these subscriptions when it has a Manage-rights
connection (`ConnectionStrings__MessageBusManagement`; chart value
`module-timing-processor.secrets.MessageBusManagement`). Every 30 seconds it reads the
agents' registration and, when it changed (and every 5 minutes anyway), makes the
subscriptions match: an `Active` agent gets one (an existing one is adopted and its
rules repaired), a revoked agent or a deleted installation loses it, `Pending` agents
are left alone, and a subscription that matches no installation and was not made by
the processor is logged and left alone. Subscriptions it made carry the user metadata
`velotime:agent-subscription`. Settings: `Timing:AgentSubscriptions:Enabled`,
`PollInterval`, `SweepInterval`. Without the connection, agents still provision their
own subscription at startup, which needs Manage rights on their runtime connection
(static mode, local development) ([agent-onboarding-plan.md](docs/agent-onboarding-plan.md)).

Every agent sends `AgentCapabilitiesV1` on `velotime-agent` at startup, when a
registered `IAgentCapabilityProvider` raises `CapabilityChanged`, and when asked with
`ReportCapabilitiesCommandV1`. Timing stores the latest report on the installation
(older reports are ignored) and shows it on the installation page, where an admin can
ask for a new one. Pass the agent type to `ConfigureAgent("P3")` (or set
`Agent:AgentType`); it should be the same constant the agent passes to
`PassingId.Create`. `Agent:AgentVersion` overrides the reported version, and
`Agent:ReportCapabilities=false` turns reports off. An agent advertises
`control.pause-resume` only when it registers an `IControlService`; without one the
pause and resume commands are logged and acknowledged. See
[passing-replay-plan.md](docs/passing-replay-plan.md) for the replay capabilities.

Agents export telemetry through `OTEL_EXPORTER_OTLP_ENDPOINT` like the services, and
send `service.version` from the same version as the capability report
(`Agent:AgentVersion`, else the entry assembly's version) unless
`OTEL_RESOURCE_ATTRIBUTES` already sets it. Set the environment there with the
current semantic convention attribute, for example
`OTEL_RESOURCE_ATTRIBUTES=deployment.environment.name=production`; the production
cluster collector adds the same attribute to every in-cluster signal.

Every agent that sends passings through `MessagingService` advertises `AgentStore`
passing replays: on `ReplayPassingsCommandV1` it re-sends the stored passings of a
range with the `ReplayRequestId` header and reports progress with
`PassingReplayStatusV1`. Set `Agent:Replay:AgentStoreEnabled=false` for an agent that
publishes passings some other way, since its store is empty. Replays go through the
same outbox in chunks and wait for it to drain, so live passings stay ahead, and are
paced to `Agent:Replay:MaxPassingsPerSecond` (default 200). On the platform they take a
separate replay lane (`timing-replay` and `statistics-replay` subscriptions and
processors). The operator procedure is in the
[operations runbook](docs/statistics-operations-runbook.md#replay-passings).

An agent that can read history from its decoder, timing server or database registers
one `IPassingReplaySource` singleton (`services.AddSingleton<IPassingReplaySource,
MySource>()`) and then also advertises `Source` replays, with the limits its
`Describe()` returns (`MaxRange = null` for none). Passings it reads are stored in the
agent store if missing and all of them are published. They must get the same passing
ID as when read live, or Timing records them as `DuplicateObservation` conflicts. Set
`ReadsInTimeOrder` when the source returns passings by ascending time, so a long
replay interrupted by a restart continues from its checkpoint. `ReadAsync` yields
`PassingReplayItem`s: a passing (it converts implicitly), or
`PassingReplayItem.Reject(reason)` for a record the agent cannot map, which is counted
as rejected instead of disappearing. The source must end the enumeration itself once
the range is covered (with its own idle timeout if the decoder has no end signal);
the library cancels it after `Agent:Replay:SourceMaxDuration` (default 6 hours) and
fails the replay as `Timeout`. Throw `PassingReplaySourceUnavailableException` when
the decoder or server drops, so the replay fails as `SourceUnavailable` rather than
with a generic error. Passings read before a failure are always published. The dummy agent's fake
source (`Dummy:ReplaySource:Enabled`, on in Development) shows both modes locally.

### Agent Enrollment and Tokens

Agents are registered by an administrator (Admin → Timing installations → **Agent access**), and Timing
dead-letters messages from agents that are unknown, not enrolled yet (`Pending`) or revoked. The operator procedure is
the [agent onboarding runbook](docs/agent-onboarding.md); the design is in
[agent-onboarding-plan.md](docs/agent-onboarding-plan.md). The Timing API trades the one-time enrollment code
for a long-lived agent secret and the secret for one-hour Service Bus SAS tokens:

- `POST /api/timing/agents/enroll` with `{ "enrollmentCode": "…" }` returns the agent ID, the agent secret
  (once), the namespace and the topic and subscription names. A code works once and for 48 hours; a new code
  replaces the agent secret when it is used. Codes are `VT1.<base64url API root>.<secret>` when the Timing API has
  `Agents:EnrollmentApiUrl` (chart `module-timing-api.agents.enrollmentApiUrl`), so the agent learns where to enroll from the code;
  the route accepts the whole code or only its secret. Without the setting, codes are bare `VT-…` secrets.
- `POST /api/timing/agents/token` with `Authorization: Bearer <agent secret>` returns a **send** token for
  `velotime-agent` and a **listen** token for `velotime-agent-control/subscriptions/<agentId>`.

Both routes are anonymous and rate limited per client address (`Agents:EnrollRequestsPerMinute`, default 10;
`Agents:TokenRequestsPerMinute`, default 60), taken from the last `X-Forwarded-For` entry the gateway adds. Tokens
are signed with two namespace shared access rules, configured on the Timing API as
`ConnectionStrings__AgentTokenSend` (a rule with **Send** only, `agent-token-send`) and
`ConnectionStrings__AgentTokenListen` (**Listen** only, `agent-token-listen`). Until both are set the token route
answers 503. Rotating a rule's key is the emergency stop: open links close within the hour, new ones fail at once,
and agents recover on their next token request. Metrics: `velotime.module.timing.agent.enrollments`,
`…agent.refused_credentials` (by endpoint and reason) and `…agent.tokens_issued`.

On the agent side, `VeloTime.Agent` needs only `Agent:AgentId` and, on the first start, `Agent:EnrollmentCode`
(environment `VELOTIME_Agent__AgentId` and `VELOTIME_Agent__EnrollmentCode`; `VELOTIME_AGENT` is an alias for the ID).
It enrolls at the address in the code (only `https`, or `http` for localhost and cluster service names), checks that
the code belongs to its agent ID, and stores the identity and the address in `agent.identity` next to its outbox; later
starts reuse them, and a different code enrolls again. `Agent:ApiUrl` overrides the address (development, or codes
without one). A used or expired code stops start-up with a message to ask for a new code. Tokens are refreshed at
half-life with backoff capped at one minute; while they are missing or expired, messages wait in the outbox and the
gauge `velotime.agent.token.expired` is 1. Publishing and the control consumer use separate buses, one token each,
and no agent provisions topology (the Timing processor creates each control subscription). With
`ConnectionStrings__MessageBus` and no enrollment settings the agent runs in static mode on that connection string and
`VELOTIME_AGENT`, as AppHost and the tests do.

#### Agent image registry

Operators pull agent images with their installation's own login to the agent image registry, an Azure Container
Registry shared by all environments (development pulls `alpha` tags, production `latest`) and created by velotime-infra `terraform/agent-registry`
([agent-registry-access-plan.md](docs/agent-registry-access-plan.md)). Admins with `timing.manage` issue, renew and
revoke it on **Agent access** → **Agent images**; the Timing API calls Azure Resource Manager with its
Keycloak-brokered identity, which holds a custom role on that registry only. It needs `AgentRegistry__ResourceId`,
`AgentRegistry__LoginServer`, `AgentRegistry__TokenPrefix` (`agent-` on production, `agent-dev-` on development) and
optionally `AgentRegistry__Repositories` (vault `velotime-agent-registry-*`) plus
`AzureIdentity`; without them the tab says no registry is set up and issuing answers 503.

#### Agent configuration

Agents describe their settings and fetch them from Timing instead of reading local files
([agent-remote-configuration-plan.md](docs/agent-remote-configuration-plan.md)). With the agent secret as bearer:
`PUT /api/timing/agents/configuration/schema` stores the agent's settings schema (one JSON Schema object per section,
in the subset the plan describes), `GET /api/timing/agents/configuration` returns the latest saved version with
secrets in clear (`ETag` per version, `304` when unchanged), and `POST /api/timing/agents/configuration/status`
records what the agent did with it. Platform administrators read and save versions through
`/api/timing/admin/installations/{id}/configuration`; a save sends `ConfigurationChangedV1` on the control topic to
agents on control protocol 2 or later. Secret settings are encrypted with `Agents__ConfigurationKey` on the Timing API
(32 random bytes in base64, vault secret `velotime-agent-configuration-key`); keep a rotated key readable in
`Agents__PreviousConfigurationKeys__0`. Without the key, Timing refuses to store secrets.

Agents built on the library declare their settings with `builder.AddAgentSettings<TOptions>(section, configurationPath)`
after `ConfigureAgent`; enrolled agents fetch their configuration at start-up (the last valid copy cached in
`agent.configuration` if Timing can't be reached or the new version is invalid), follow changes on `ConfigurationChangedV1` and every 5 minutes, and report `Applied`,
`Rejected`, `RestartPending` or `WaitingForConfiguration`. Workers that need the configuration await
`IAgentConfigurationGate`. A change to a `[RestartRequired]` setting makes the agent exit with code 75, so run it under a
service manager that restarts it (compose `restart: unless-stopped`, systemd `Restart=on-failure`, Kubernetes).
Environment variables and the command line still win over remote values and are reported as local overrides.

In Admin, platform administrators edit the settings on the installation's **Configuration** tab (form rendered from
the agent's schema, secrets write-only, **History** with per-setting changes and **Restore**). To set up an installation
before its agent first starts, give it the expected **Agent type** on the installation form; the settings of that type
(reported by any agent of it) can then be saved, and the agent finds them on its first start.

### Transponder Ownership Events

The Timing API queues [TransponderOwnershipChanged](src/Module.Timing.Interface/Messages/TransponderOwnershipChanged.cs)
in a PostgreSQL transactional outbox within the same transaction as the ownership
change. Either both commit or neither does. A committed request does not wait for
Azure Service Bus delivery, so broker outages do not prevent saving ownership.
Serialization/outbox persistence failures roll back the mutation and return HTTP
500; they are not reported as ownership conflicts.

Each event contains a stable `EventId`, `TransponderId`, and a `Changes` list
ordered by ownership record ID. Each change includes `Before` and `After`
snapshots with the record ID, transponder ID, owner ID, inclusive UTC start,
and optional exclusive UTC end. Creation has a null `Before`; deletion has a null
`After`. Registration/reconciliation, claiming, admin creation/editing, ending,
deletion, and the legacy add-owner endpoint queue one event per changed operation,
including historical and future periods. Reconciliation groups updates and
deletions into one event. No event is queued for unchanged saves, repeated
claims/registrations, confirmation previews, rejected requests, or failed
transactions. Reaching a period's start or end time does not itself queue an event.

The API host dispatches committed messages using SlimMessageBus's PostgreSQL
DbContext outbox integration. Messages go to the existing `velotime-timing-test`
topic as JSON, with `MessageName = TransponderOwnershipChanged`, the transponder
ID as `SessionId`, and `EventId` as `MessageId`. The topic must already exist;
the API does not provision Service Bus topology. Configure
`ConnectionStrings__MessageBus` for the Timing API. Aspire provides the
`MessageBus` reference; Helm exposes `secrets.MessageBus`. With `existingSecret`,
include the `ConnectionStrings__MessageBus` key in that secret.

Delivery is **at least once**: consumers must be idempotent or deduplicate by
`EventId`, which is preserved through retries and restarts. The Statistics
processor reconciles profile links against current ownership, making repeated
deliveries and replayed snapshots safe without a processed-event table. The outbox
preserves its sequence across API instances and dispatches one event at a time
to prevent later events overtaking a failed event. Timing.Processor enqueues
`PassingRecordedV1` into the same `timing.smb_outbox`, so both hosts register every
Timing producer, and a blocked event delays all Timing events. Idle polling is every
five seconds; the Service Bus client's retry policy applies to transport sends.
The library delivery-attempt limit is set to `int.MaxValue` rather than the
three-attempt default so ordinary outages do not exhaust retries.

#### Statistics profile assignment

The Statistics processor consumes passing facts (`PassingRecordedV1`) and ownership
changes on `velotime-timing-test`, subscription `statistics`. If subscription filters
are managed externally, allow both message types (`MessageName`) and retain session
support. Statistics no longer publishes to itself: `SampleComplete` and `EntryCreated`
and the `statistics` subscription on `velotime-statistics` were removed in Phase 2 of
the replay-safe statistics plan. Before/after periods identify impacted entries, including
entries losing coverage after an ownership is shortened, moved, or deleted.
The processor reads all current ownership periods from
`GET /api/timing/ownerships/{transponderId}`; it does not apply stale event
snapshots as the desired state or access the Timing database.

An entry belongs to an owner only when one ownership period contains the entire
entry: `TimeStart >= OwnedFrom`, `TimeStart < OwnedTo`, and `TimeEnd <= OwnedTo`
for a bounded period. An entry ending exactly at the ownership end is included;
one starting at that instant is not. Open-ended periods have no upper bound.
Entries spanning ownership boundaries have no profile link. The processor clears
stale links but does not recalculate durations, speeds, or statistics definitions.
Simple and multi-entry creation use the same assignment rules, including when
the ownership event arrived before the entry existed.

Owners map to `StatsProfile.UserId`. WebUI creates a missing profile at sign-in, public
and named after the account (`NewRiderProfile`), so new riders normally have one before
their first result. The processor creates any profile still missing with the display name `Rider {owner GUID}` and **`IsPublic = true`**. This makes
their eligible results visible in public statistics. Existing profile names and
privacy settings are preserved. The processor does not look up names in Keycloak.

The processor serializes creation/reconciliation per transponder using a
Statistics-owned PostgreSQL transaction advisory lock, with ordered owner locks
to prevent duplicate profile creation across transponders/replicas. Profile
updates and entry creation commit together, before downstream entry messages are
published. Ownership changes in Timing remain independently transactional and
converge through subsequent events. Timing lookup failures fail processing for
normal message retry, rather than clearing links as if ownership were empty.

The read endpoint requires `timing.ownership.read` (or existing Timing/global
administration permission). The checked-in realm assigns the narrow
`statistics-processor` realm role to the
`velotime.statistics.processor` service account. For existing realms, create that
role and assign it to the processor service account; include realm roles and the
application audience in its access tokens. This role does not grant ownership
mutations or Timing administration. Configure the processor's existing
`CLIENT_SECRET` and Keycloak connection, plus Timing service discovery.
Aspire supplies the Timing API reference/readiness dependency; Helm supplies
`services__module-timing-api__http__0`. No Statistics schema migration is required.
This is not a blanket historical backfill: unaffected historical entries are
updated only by a relevant ownership event.

PostgreSQL ownership/concurrency tests create and drop uniquely named isolated
databases. Set `VELOTIME_TEST_STATISTICS_POSTGRES` to a test connection with
database create/drop privileges, then run:

```sh
OIDC_AUDIENCE=https://test.invalid dotnet test src/VeloTime.Workers.Test/VeloTime.Workers.Test.csproj --logger "trx" /p:CollectCoverage=true /p:CoverletOutputFormat=lcov
```

The same variable enables Statistics profile API concurrency tests:

```sh
OIDC_AUDIENCE=https://test.invalid dotnet test src/Module.Statistics.Api.Test/VeloTime.Module.Statistics.Api.Test.csproj --filter FullyQualifiedName~StatsProfile --logger "trx"
```

These tests verify concurrent ensure/create requests and API/processor profile-lock
interoperability against real PostgreSQL, using unique disposable databases. CI
sets the variable for its isolated PostgreSQL service. Without it, PostgreSQL tests
are explicitly skipped; ordinary endpoint tests still run on SQLite.

Run the existing Timing EF migration worker before starting the API so the
`timing` schema exists. At API startup, the library applies its supported outbox
migrations in that schema, creating `timing.smb_outbox`,
`timing."__EFMigrationsHistory"`, indexes, and its locking function. These are
separate from EF's module migration history in the `ef` schema; no EF model change
is needed. The API database role needs schema `USAGE`/`CREATE`, permission to
create the outbox tables/indexes/function, and read/write/delete/execute access
to those objects. Startup waits for outbox initialization and fails explicitly
if it cannot complete. Build-time OpenAPI generation skips messaging startup.

Delivery failures are logged by SlimMessageBus. Inspect `timing.smb_outbox`:
`delivery_complete = false AND delivery_aborted = false` is the pending backlog;
`timestamp` shows its age, `delivery_attempt` shows attempts, and
`delivery_aborted = true` requires operator investigation (for example an
unresolvable event type after a deployment). Keep event contracts compatible
across replicas and restarts. Fix the underlying cause before requeueing an
aborted message; do not generate a replacement event ID. Delivered messages older
than three days are cleaned hourly in batches of 100. Pending and aborted events
are not removed by that cleanup.

Outbox integration tests use real PostgreSQL and the real SlimMessageBus dispatcher
with a controlled Azure sender, without a live broker. Set
`VELOTIME_TEST_OUTBOX_POSTGRES` to a test PostgreSQL connection whose role can
create/drop databases, then run:

```sh
OIDC_AUDIENCE=https://test.invalid dotnet test src/Module.Timing.Api.Test/VeloTime.Module.Timing.Api.Test.csproj --logger "trx" /p:CollectCoverage=true /p:CoverletOutputFormat=lcov
```

Each outbox test uses a uniquely named temporary database and removes it afterward.
Without that variable the PostgreSQL tests are explicitly skipped, not replaced by
SQLite atomicity tests. CI supplies an isolated PostgreSQL service and runs them.

### Access-Token Audience Configuration

Set `OIDC_AUDIENCE` to the public application base URL in all three domain APIs,
for example `https://development.veloti.me` for development or
`https://veloti.me` for production. Set the `velotime-audience` mapper's Included
Custom Audience in the `velotime-web` client scope to the same URL. Direct API startup fails if this setting is
missing, blank, or not an absolute HTTP(S) URL without credentials, query, or
fragment. The audience is matched exactly, including any trailing slash; it is
not inferred from the API listener, request host, or Keycloak issuer.

Only local Aspire runs in the Development environment supply
`https://development.veloti.me` when `OIDC_AUDIENCE` is absent. AppHost passes the
same value to Keycloak and all three APIs. An explicitly configured value takes
precedence; a blank or invalid value is rejected. To override it locally:

```bash
OIDC_AUDIENCE=https://preview.example dotnet run --project src/AppHost
```

There is no production default, API-level default, or published AppHost parameter
default. Published deployments must supply the required `oidc-audience` parameter.
For direct API deployments, explicitly set `OIDC_AUDIENCE` on each API process.
The checked-in realm import uses the development URL; update its audience mapper
when configuring a different environment.

The local Aspire realm import uses the `StatisticsProcessorSecret`,
`TimingProcessorSecret`, and `UserDirectorySecret` AppHost parameters for both
Keycloak's service-account clients and the matching worker processes (the frontend for `UserDirectorySecret`). Configure
these secret parameters to the same values when running AppHost.

Existing realms are not updated by editing the import or restarting Keycloak.
In the `velotime-web` client scope, edit the `velotime-audience` mapper: set
**Included Custom Audience** to the same URL configured in the APIs. Keep
access-token inclusion enabled and ID-token inclusion disabled. Update equivalent
service-account mappers/scope assignments if applicable. Coordinate this change
with the API deployment: `velotime.api` is no longer accepted.
Sign out and back in, and obtain fresh service-account tokens after the change.
WebUI client IDs, ID-token validation, and administrator permissions are unchanged.

The application chart accepts an optional
`global.oidcAuthority` containing the full Keycloak base URL, such as
`https://identity.example.com`. When configured, each VeloTime workload's ConfigMap
sets `services__keycloak__https__0` to that exact URL and
`ConnectionStrings__keycloak` to the URL followed by `/realms/velotime`, removing
trailing slashes before appending the realm path. The default is empty and omits
both settings. It does not replace the API audience setting.

Build-time OpenAPI generation starts the API hosts and therefore also requires an
explicit audience. CI and package/container build jobs configure `https://build.invalid`
only for this tooling; this value is not an application default or container runtime
setting. For local solution builds/tests without another configured value:

```bash
OIDC_AUDIENCE=https://build.invalid dotnet build --configuration Release
OIDC_AUDIENCE=https://build.invalid dotnet test --logger "trx" /p:CollectCoverage=true /p:CoverletOutputFormat=lcov
```

The browser-local registration date helper also has dependency-free JavaScript tests:
`node --test src/VeloTime.Platform.Test/RegistrationDates.test.mjs` (Node.js 22+).

Ownership mutations use a PostgreSQL transaction advisory lock per transponder and
the existing unique system/SystemId index. Self-service endpoints derive the owner
from the authenticated subject; they do not accept an owner ID. Ending retains the
ownership period; deleting removes only that period, not the transponder or results.

The Timing and Facilities API test factories can target a **disposable test database
only** using `VELOTIME_TEST_POSTGRES`. Their setup deletes and recreates that database;
run these suites separately when sharing a test database. With this setting,
competing-claim tests run concurrently against real PostgreSQL and link mutations
exercise PostgreSQL transaction locks. The default SQLite test run checks the same
ownership conflict sequentially.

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
to see SQL again. See [AgentLogDefaults.cs](agent/src/Agent/Logging/AgentLogDefaults.cs).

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

### Maintenance releases

Every release must run against the schema and topology of the release after it (see
[the compatibility rule](docs/production-cluster-plan.md#compatibility-rule-for-migrations-and-topology)).
The `release-compat` check on pull requests into `develop` fails when a new migration drops or
renames a table, column or schema, makes a column `NOT NULL` (EF calls or raw SQL in
`Up()`), or when `topology.json` removes or changes a subscription or rule. The pull
request then ticks one box under **Release compatibility**:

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

Run the chart dependency updates from the `charts` job in [CI](.github/workflows/ci.yml)
first. These tests do not replace a disposable-cluster acceptance test: exercise a
fresh install, no-op/pending upgrade, failed migration, timeout, and retry; confirm
failed pre-upgrade hooks leave application Deployment image/spec updates unapplied.

## Message bus topology deployment

Azure Service Bus topics, subscriptions, and subscription filter rules are owned by
the [topology job](src/MessageBus.Topology/), not the applications. APIs and
processors run with SlimMessageBus topology provisioning disabled and only send to
or receive from entities that already exist.

The application `velotime` chart runs the job as a `pre-install,pre-upgrade`
hook (weight `-10`), after its hook ConfigMap (`-20`) and before the schema
migration Jobs (`0`–`3`). A failed or timed-out job fails the install/upgrade
before any Deployment changes. Successful Jobs are deleted; failed Jobs remain for
`kubectl logs` until the next attempt.

### Management connection string

The job needs a Service Bus connection string with **Manage** rights. Keep it
separate from the runtime `ConnectionStrings__MessageBus` (Send/Listen) used by
the services. The chart never renders this credential. It reads it from a Secret
that must exist before install/upgrade starts, typically synced by
[External Secrets](https://external-secrets.io/):

```yaml
messageBusTopology:
  existingSecret:
    name: velotime-messagebus-management   # default
    key: ConnectionStrings__MessageBusManagement   # default
```

```yaml
apiVersion: external-secrets.io/v1
kind: ExternalSecret
metadata:
  name: velotime-messagebus-management
spec:
  secretStoreRef: { kind: ClusterSecretStore, name: <store> }
  target: { name: velotime-messagebus-management }
  data:
    - secretKey: ConnectionStrings__MessageBusManagement
      remoteRef: { key: <servicebus-manage-connection-string> }
```

Manage this ExternalSecret outside the `velotime` release (or in an earlier
release), because pre-install hooks run before ordinary release resources exist.
Rendering fails if `existingSecret.name` is empty while the job is enabled. Set
`messageBusTopology.enabled: false` only when the topology is managed by other
means.

### Declaring the topology

`messageBusTopology.topics` is the complete declared topology. Override the whole
list in a values file to manage topics, subscriptions, and filters without code
changes. The defaults in [values.yaml](charts/velotime/values.yaml) mirror the
names used in code and the provisioner's bundled
[topology.json](src/MessageBus.Topology/topology.json); a chart test keeps the two
identical.

```yaml
messageBusTopology:
  topics:
    - name: velotime-agent
      subscriptions:
        - name: timing
          requiresSession: true          # immutable after creation
          maxDeliveryCount: 10           # optional; omitted values are not reconciled
          lockDuration: "00:01:00"       # .NET TimeSpan format
          rules:
            - name: PassingObservedV1
              sqlFilter: MessageName = 'PassingObservedV1'
            - name: ByHeader
              correlationFilter:
                properties: { MessageName: PassingObservedV1 }
```

The [values schema](charts/velotime/values.schema.json) and the job both validate
the topology: every subscription needs at least one rule, each rule has exactly
one of `sqlFilter` or `correlationFilter`, and rule names must not start with `$`.
The job also rejects constant SQL filters: a filter, or any top-level `OR` branch,
must reference at least one message property. This rejects catch-all spellings
such as `1=1`, `(2 = 2)`, `'a'='a'` and `MessageName = 'X' OR 1=1`. The check is
structural, not a full SQL evaluator, so keep filters simple.

### Reconciliation semantics

- **No catch-all rule.** Service Bus adds a `$Default` (`1=1`) rule to every
  subscription created without one. The job creates each missing subscription
  together with its first declared rule, so `$Default` is never created.
- **Rules converge.** On declared subscriptions, missing rules are created and
  changed filters/actions updated *before* undeclared rules (including an existing
  `$Default`) are deleted, so a subscription never has zero rules. The first run
  against subscriptions previously created by SlimMessageBus removes `$Default`.
- **Additive for entities.** Missing topics/subscriptions are created and declared
  mutable settings updated. Undeclared topics and subscriptions are never deleted.
  This includes the per-agent control subscriptions that agents create at runtime.
- **Immutable conflicts fail.** A different `requiresSession` (subscriptions) or
  `requiresDuplicateDetection` (topics) fails the job with a nonzero exit. Recreate
  the entity manually after draining it.

Re-running the job against an up-to-date namespace makes no changes.

Uninstall does not remove the retained hook ConfigMap:

```bash
kubectl -n <namespace> delete configmap \
  -l 'app.kubernetes.io/instance=<release>,velotime.io/messagebus-topology=true'
```

### Local development

Aspire runs the `messagebus-topology` project before the APIs and processors
only when `ConnectionStrings:MessageBusManagement` is configured for the AppHost
(for example with `dotnet user-secrets`). Otherwise, local services rely on
topology that already exists. To run the job directly:

```bash
ConnectionStrings__MessageBusManagement='<manage connection string>' \
  dotnet run --project src/MessageBus.Topology
```

Set `MessageBusTopologyFile=<path>` to use a different topology file. It replaces
the bundled `topology.json` rather than merging with it.

## Roadmap

- [] User authentication
    - [] Authorization
    - [] Strava account linking
    - [] Social media account linking

See the [open issues](https://github.com/asbjorjo/VeloTimer/issues) for a full list of proposed features (and known issues).

<p align="right">(<a href="#top">back to top</a>)</p>



<!-- CONTRIBUTING -->
## Contributing

Contributions are what make the open source community such an amazing place to learn, inspire, and create. Any contributions you make are **greatly appreciated**.

If you have a suggestion that would make this better, please fork the repo and create a pull request. You can also simply open an issue with the tag "enhancement".
Don't forget to give the project a star! Thanks again!

1. Fork the Project
2. Create your Feature Branch (`git checkout -b feature/AmazingFeature`)
3. Commit your Changes (`git commit -m 'Add some AmazingFeature'`)
4. Push to the Branch (`git push origin feature/AmazingFeature`)
5. Open a Pull Request

<p align="right">(<a href="#top">back to top</a>)</p>



<!-- LICENSE -->
## License

No license yet. See `LICENSE.txt` later.

<p align="right">(<a href="#top">back to top</a>)</p>



<!-- CONTACT -->
## Contact

Asbjørn L. Johansen - [@asbjorjo](https://twitter.com/asbjorjo) - asbjorjo@gmail.com

Project Link: [https://github.com/asbjorjo/VeloTimer](https://github.com/asbjorjo/VeloTimer)

<p align="right">(<a href="#top">back to top</a>)</p>



<!-- ACKNOWLEDGMENTS -->
## Acknowledgments

* [Best-README-Template](https://github.com/othneildrew/Best-README-Template)

<p align="right">(<a href="#top">back to top</a>)</p>



<!-- MARKDOWN LINKS & IMAGES -->
<!-- https://www.markdownguide.org/basic-syntax/#reference-style-links -->
[contributors-shield]: https://img.shields.io/github/contributors/asbjorjo/VeloTimer.svg?style=for-the-badge
[contributors-url]: https://github.com/asbjorjo/VeloTimer/graphs/contributors
[forks-shield]: https://img.shields.io/github/forks/asbjorjo/VeloTimer.svg?style=for-the-badge
[forks-url]: https://github.com/asbjorjo/VeloTimer/network/members
[stars-shield]: https://img.shields.io/github/stars/asbjorjo/VeloTimer.svg?style=for-the-badge
[stars-url]: https://github.com/asbjorjo/VeloTimer/stargazers
[issues-shield]: https://img.shields.io/github/issues/asbjorjo/VeloTimer.svg?style=for-the-badge
[issues-url]: https://github.com/asbjorjo/VeloTimer/issues
[license-shield]: https://img.shields.io/github/license/asbjorjo/VeloTimer.svg?style=for-the-badge
[license-url]: https://github.com/asbjorjo/VeloTimer/blob/master/LICENSE.txt
[linkedin-shield]: https://img.shields.io/badge/-LinkedIn-black.svg?style=for-the-badge&logo=linkedin&colorB=555
[linkedin-url]: https://linkedin.com/in/asbjorjo
