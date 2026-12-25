# Access control

Keycloak handles sign-in only. Who may do what comes from the Access module (`Module.Access`, schema `access`;
see [docs/access-control-plan.md](../access-control-plan.md) and [api/access-contract.md](../../api/access-contract.md)).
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

Phase 2 opens the facility pages ([api/access-contract.md](../../api/access-contract.md#facility-scope-phase-2)). The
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
BFF `GET /api/admin/access/audit` ([api/access-contract.md](../../api/access-contract.md#audit)), shown as "Access history" on
`/admin/access`; a rider sees their own coach history under Account → Privacy through `GET /api/access/me/coach-history`.

Phase 3 adds coaches ([api/access-contract.md](../../api/access-contract.md#coach-access-phase-3)). A rider manages them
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

Phase 4 closes the remaining anonymous Timing reads ([api/access-contract.md](../../api/access-contract.md#timing-reads-and-removed-routes)).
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

## Access-Token Audience Configuration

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
