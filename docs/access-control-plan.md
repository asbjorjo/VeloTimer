# Fine-grained access control

Status: approved plan; phases 1–4 implemented (see [api/access-contract.md](../api/access-contract.md)). Decisions confirmed by the owner on 2026-11-30. Surveyed `v2` at
2.1.0-alpha.92 on 2026-11-29.

## Summary

Keep Keycloak for login and service clients, and move all human authorization into a new app-owned **Access**
module that stores scoped grants (who has which role on which facility or rider) and hands each API a small per-user
snapshot to check locally.

- Grants are shaped like relationship tuples (`user` · `role` · `facility:F` or `rider:R`), so a later move to
  OpenFGA or SpiceDB is a storage swap, not a redesign.
- Each module keeps deciding which facility or rider a resource belongs to (a display's facility, an installation's
  facility at a given time), because only it knows.
- Facility admins grant facility roles themselves, and riders invite their own coaches. Nobody opens the Keycloak
  console to give someone access.
- Keycloak keeps one human role, `velotime-admin`, as the break-glass platform admin. Service client roles stay as
  they are.

Four phases after this docs change: the Access module and platform roles, facility-scoped roles, coach delegation,
then cleanup.

## How access works today

Every human permission today is global: a Keycloak realm role becomes `velotime_permission` claims in
`RealmPermissionClaimsTransformation` ([AdministrationAuthorization.cs](../src/Module.Common/AdministrationAuthorization.cs)),
and APIs, BFF routes and pages check named policies over those claims.

| Keycloak realm role | Permissions it grants | What it unlocks |
| --- | --- | --- |
| `velotime-admin` | all, incl. `velotime.admin` | everything, plus Notifications admin (global-only) |
| `facilities-admin` | `facilities.admin`, timing link, references | every facility, course layouts, course point links |
| `timing-admin` | `timing.admin`, timing link, references | every installation, all transponders and ownerships, loop health, samples |
| `statistics-admin` | `statistics.admin`, references | definitions, recompute, entry invalidation, profile writes |
| `displays-admin` | `displays.admin`, references | every display at every facility |
| `statistics-processor` (service) | `timing.ownership.read` | ownership lookups for the processor |
| `velotime-users-migration` (service) | composite of timing and statistics admin | user import |

What makes this painful:

- **No scope.** A role cannot say "only at Sola Arena". `Display` already carries `FacilityId` and installations
  have dated `InstallationFacilityAssignment`s, but no check uses them.
- **Keycloak console for every grant.** New roles must be created by hand in the existing realm (as with
  `displays-admin`), and changes reach a user only on their next token (5 minute lifespan) or login.
- **Two copies of the role map.** [WebUI.Mud.Client/AdministrationPolicies.cs](../src/WebUI.Mud.Client/AdministrationPolicies.cs)
  repeats the server map and has already drifted: it has no Displays policy.
- **Ownership and privacy are hand-written.** Endpoints compare `sub` with an owner id, and privacy is one
  `StatsProfile.IsPublic` flag in Statistics. There is no way to say "this coach may see my private data".
- **Read-only is missing.** `Transponder.Status.Admin` and `Timing.Admin` mix viewing and editing, so
  troubleshooting needs a full Timing admin.

## Use cases

| # | Who | May do | Scope | Must not |
| --- | --- | --- | --- | --- |
| 1 | Coach | See a private rider's sessions, entries and charts | one rider, until revoked | edit the rider's profile or transponders |
| 2 | Facility admin | Edit the facility, course layouts, displays, timing at it; grant facility roles to others | one facility | touch other facilities or global definitions |
| 3 | Facility display admin | Create, edit and publish displays and their images | displays of one facility | anything else, even reading timing |
| 4 | Facility timing viewer | See installations, loop health, and transponders seen there (last seen, hits, strength) | one facility | edit anything |
| 5 | Platform admin | Everything, including global statistics definitions and notifications | platform | — |
| 6 | Service client | What it does today (processor ownership reads, user import) | platform | — |

A rider is always allowed to see and edit their own data; that is ownership, not a grant.

## Options compared

App-owned grants win for a one-person alpha: they cover every use case, add one ordinary module instead of a new
stateful system, and keep grant management inside the VeloTime UI.

| Option | Grants live in | Coach delegation | Facility scope | Filtering lists ("facilities I can see") | New things to run | Who manages grants | Verdict |
| --- | --- | --- | --- | --- | --- | --- | --- |
| **A. App-owned Access module** (chosen) | `access` schema in our PostgreSQL | invite link, owner revokes | yes; modules resolve resource to facility | easy: snapshot gives facility ids for a SQL `IN` | one more module API, like Displays | facility admins and riders, in the VeloTime UI | best fit now |
| B. OpenFGA or SpiceDB (Zanzibar-style ReBAC) | separate service and store | native (`rider#coach`) | native, but every display, installation and dated assignment must be mirrored as tuples | needs ListObjects or a lookup call per list | a new service, its schema migrations, tuple sync from every module | our UI over its API | strong model, too much sync and ops for now; keep as the later path |
| C. Keycloak Authorization Services (UMA) | Keycloak | UMA sharing exists but is a heavy flow | resources must be registered in Keycloak per facility and display | per-request permission ticket or RPT | nothing new, but Java-first tooling and no maintained .NET adapter | Keycloak console or its admin API | the current pain, made deeper |
| D. Keycloak groups per facility | Keycloak | no | groups in token | from token claims | nothing new | Keycloak console | cheap, but tokens grow, changes wait for a new token, no delegation |
| E. Policy engine (OPA, Cedar, Cerbos) | rules as code; data still ours | yes, given our data | yes, given our data | partial evaluation is complex | a sidecar or library | ours | solves rules, not data; our rules are simple enough for C# |

Why A keeps the door open to B: grants are stored as `subject · role · object` with objects `platform`,
`facility:<id>` and `rider:<id>`, which is the tuple shape OpenFGA and SpiceDB use. If the model ever needs deep
hierarchies (organisation → facility → display, clubs, teams), the Access module can delegate its check to one of
them without the other modules changing.

## Model

Roles are fixed in code and map to permissions; grants attach a role to a user on one scope; APIs check permissions
on a resource, never roles.

### Roles

| Role | Scope | Permissions |
| --- | --- | --- |
| `platform-admin` | platform | all permissions on every scope, incl. `access.manage` on the platform |
| `statistics-definitions-admin` | platform | `statistics.definitions.manage`, `statistics.recompute` |
| `facility-admin` | facility | `facility.manage`, `displays.manage`, `timing.view`, `timing.manage`, `transponders.view`, `entries.moderate`, `access.manage` (facility roles only), `notifications.manage` (facility notices, added with issue #213) |
| `facility-display-admin` | facility | `displays.manage` |
| `facility-timing-viewer` | facility | `timing.view`, `transponders.view` |
| `coach` | rider | `rider.view` (sessions, entries, charts, statistics items) |

A facility admin can grant and revoke only facility roles on their own facility, and cannot remove the last
facility admin. Only a platform admin can grant `platform-admin`, or `facility-admin` on a facility with none.

### Data (schema `access`)

- `grant`: id, subject_user_id, role, object_type (`platform` · `facility` · `rider`), object_id, granted_by,
  granted_at, expires_at (optional), revoked_at, revoked_by, invite_id, subject_name (the holder's display name when
  granted, phase 3). Revoked rows are kept as the audit trail.
- `invite`: id, token hash, role, object, created_by, expires_at (7 days), max uses 1, accepted_by, accepted_at.
  Invites avoid a user search, so nobody can browse the user list.

### How a check runs

1. Access builds a user's **snapshot**: platform roles plus `(permission, object)` pairs, usually a handful of rows.
   Platform admin is also derived from the `velotime-admin` realm role, so the first admin needs no seed.
2. Modules load it from Access with their service token, cache it in the existing HybridCache (memory plus Valkey)
   for 60 seconds, and drop it early on an `AccessGrantsChangedV1` message.
3. The owning module resolves the resource to its scope: Displays reads `display.FacilityId`, Timing uses the
   installation's current facility assignment for edits and the assignment at the passing's time for passing reads,
   Statistics uses the entry's facility or rider.
4. A resource-based handler in `Module.Common` answers `AuthorizeAsync(user, FacilityScope(F), "displays.manage")`.
   Lists filter with `snapshot.ObjectsWith("timing.view")` in SQL.
5. The BFF exposes `/bff/access/me` so the WebAssembly client shows only what the user can use. Its duplicated role
   map is deleted.

Service clients keep Keycloak realm roles mapped to permissions as today; that is the part Keycloak does well.

As built in phase 1: services load the snapshot with the caller's own token rather than a service token, cache it for
30 seconds, and rely on Access removing the cache key (the shared cache's Redis backplane evicts every replica)
instead of an `AccessGrantsChangedV1` message, so there is no Access topic. The BFF route is `/api/access/me`.

When Access is slow or down, a request never fails on the snapshot: a load gets 3 seconds, then the user's last good
grants (kept in process for 5 minutes) stand in, or no grants when there are none. After a timeout or an unreachable
Access the process skips Access for 15 seconds. The WebUI's claims transformation skips the lookup on endpoints that
never use grants (public info screens and static assets), and public screens render their last good view on any failure.

## Phases

Each phase is one VeloTimer PR into v2, plus an infra PR where noted. Existing grants are not migrated (alpha);
admins are re-granted by hand after phase 1.

0. **Docs**: this plan.
1. **Access module and platform roles.** New `Module.Access` (Api, Client, Interface, Migration, like Displays)
   with `grant`, `invite`, snapshot endpoint, `AccessGrantsChangedV1`; resource-based handlers and snapshot cache in
   `Module.Common`; today's global policies rewritten as platform-scope permissions; `/bff/access/me` and removal of
   the client role map; Admin → Access page (grants, invites, revoke). Infra: deploy the Access API, its Keycloak
   client, the message topic, and delete the `facilities-admin`, `timing-admin`, `statistics-admin` and
   `displays-admin` realm roles.
2. **Facility scope.** Facilities, Displays and Timing checks take the facility; facility pickers and the admin side
   rail show only granted facilities; a new read-only Timing endpoint and page "Transponders seen here" (last N days:
   code, type, last seen, hits, strength, owner per decision 4); loop health read for viewers; `entries.moderate` on
   Statistics entry invalidation per facility. Depends on the Displays admin editor (info screens phase 4) having
   landed, so it can be scoped in the same PR.
3. **Coach delegation.** Rider creates a coach invite under Account → Privacy, sees and revokes coaches there;
   Statistics gets `riders/{id}` reads that check `rider.view` (same shapes as `/me`); My riding gets a
   "Riders I coach" switcher; coaches can leave.
4. **Cleanup and tests.** Delete `AdministrationAuthorization` constants and the human mappings in
   `RealmPermissionClaimsTransformation`; a permission matrix test per role and endpoint (requirement tests); an
   audit list of grant changes in the Access page. The remaining anonymous Timing installation reads require sign-in,
   and the unused agent routes and raw sample lists are removed.

## Decisions

Confirmed by the owner on 2026-11-30.

1. **App-owned grants (option A)** over OpenFGA, SpiceDB or Keycloak Authorization Services, tuple-shaped so B stays
   possible.
2. **Platform admins and private data:** private riders' data is visible to platform admins only in existing admin
   tools (entries list, recompute), not in the rider pages; a platform admin who wants the coach view needs an
   invite like anyone else. Exception (owner, 2026-12-02, for testing): a platform admin may grant themselves the
   coach role on any rider without an invite; the rider sees and can revoke it like any coach.
3. **Finding people when granting a role:** single-use invite links (7 days) for both facility roles and coaches, or a
   direct grant to an existing account (owner, 2026-12-01): admins on `/admin/access` search people by name, username
   or email (results show names only), and riders add a coach by exact email. Anyone who may invite may grant
   directly.
4. **Transponder owner for timing viewers:** profile name if the profile is public, otherwise "Private rider"; never
   email or user id.
5. **What coaches see:** the same as the rider's own My riding pages, read-only; no editing of statistics items or
   sets.
6. **Coach grant expiry:** none by default, optional end date on the invite; either side can revoke at any time.
7. **Facility-scoped notifications:** not in this plan. Added later with issue #213: `facility-admin` holds
   `notifications.manage` on its facility and writes that facility's notices; global notices stay platform-only.
8. **`velotime-admin` realm role:** kept as break-glass and bootstrap only; every other human role moves to Access.
9. **Facility timing operator role:** not yet; `facility-admin` covers it. Adding a role later is one line in the
   role table.
