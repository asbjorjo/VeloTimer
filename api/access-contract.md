# Access API contract

Phase 1 of [docs/access-control-plan.md](../docs/access-control-plan.md): grants, invites and the per-user snapshot
that every service checks. The OpenAPI specification is [specs/access.yaml](specs/access.yaml);
the NSwag client is `Module.Access.Client` (`AddAccessClient()`, service `module-access-api`). DTOs, the role
catalogue (`AccessRoles`, `AccessPermissions`, `AccessObjectTypes`) and the named policies (`AccessPolicies`) live in
`Module.Access.Interface`.

## Routes

Every route needs a bearer token with a `sub`. Services and the WebUI call Access with the caller's own token, so
Access always sees the real user.

| Route | Who | Result |
| --- | --- | --- |
| `GET /api/access/me/snapshot` | any user | `AccessSnapshotDTO` from the caller's live grants only (realm roles are merged by the calling service) |
| `GET /api/access/grants?objectType=&objectId=&includeRevoked=` | managers of the object | `AccessGrantDTO[]` on one object, newest first (at most 200). `objectType` defaults to `platform`, which takes no `objectId` |
| `GET /api/access/grants?mine=true` | any user | the caller's own live grants |
| `POST /api/access/grants` | managers of the object (the same callers who may invite) | 201 `AccessGrantDTO`; body `CreateAccessGrantRequest(userId, role, objectType, objectId?, expiresAt?, subjectName?)` |
| `DELETE /api/access/grants/{id}` | managers of the object, or the holder | `AccessGrantDTO` (revoked). Idempotent |
| `GET /api/access/invites?objectType=&objectId=` | managers of the object | `AccessInviteDTO[]`, newest first (at most 200) |
| `POST /api/access/invites` | managers of the object | 201 `AccessInviteCreatedDTO(invite, token)`; body `CreateAccessInviteRequest(role, objectType, objectId?, grantExpiresAt?)`. The token is returned only here |
| `DELETE /api/access/invites/{id}` | managers of the object | `AccessInviteDTO`; revokes an open invite, leaves an accepted one as is |
| `POST /api/access/invites/preview` | any user | `AccessInvitePreviewDTO(role, objectType, objectId, expiresAt, status)`; body `AccessInviteTokenRequest(token)` |
| `POST /api/access/invites/accept` | any user | `AccessGrantDTO` for the caller; body `AccessInviteTokenRequest(token)` |
| `GET /api/access/audit?objectType=&objectId=&limit=100` | managers of the object | `AccessAuditEventDTO[]`, newest first (`limit` 1 to 200, default 100); see [Audit](#audit) |
| `GET /api/access/me/tokens` | any user (Keycloak token) | `PersonalTokenDTO[]`, the caller's tokens, newest first, revoked ones included; see [Personal access tokens](#personal-access-tokens) |
| `POST /api/access/me/tokens` | any user (Keycloak token) | 201 `PersonalTokenCreatedDTO(token, value)`; body `CreatePersonalTokenRequest(name, expiresAt?, scopes?)`. The value is returned only here |
| `DELETE /api/access/me/tokens/{id}` | the token's owner | `PersonalTokenDTO` (revoked); 404 `token_not_found` for anyone else's. Idempotent |
| `GET /api/access/me/token` | a personal access token | `PersonalTokenIdentityDTO(tokenId, userId, scopes, expiresAt)`: what the bearer token stands for |

"Managers of the object" means `access.manage` on it: platform admins for the platform, `facility-admin` (or a
platform admin) for a facility, and only the rider themself for a rider. Platform admins cannot create coach
invites for a rider.

## Rules

- A role must match its object type (`platform-admin` on the platform, `facility-admin` on a facility, `coach` on a
  rider). A platform object has no id; facility and rider objects need one. Access does not check that the facility
  exists (alpha; the WebUI only offers known facilities).
- One live grant per (user, role, object). An expired one is closed and replaced; a live one returns 409
  `already_granted`.
- Invites last seven days and are single use. Only the SHA-256 hash of the 256-bit token is stored. Accepting an
  expired, revoked or used invite returns 409 `invite_unavailable`; a rider cannot accept a coach invite for
  themself (400 `scope_mismatch`).
- The last live `facility-admin` of a facility can only be revoked by a platform admin (409 `last_facility_admin`).
- Grants may end (`expiresAt`, or `grantExpiresAt` on an invite); an ended grant drops out of the snapshot.
- `AccessGrantDTO.subjectName` is the holder's display name when the grant was made (nullable, at most 200
  characters). Accepting an invite records the token's `name` claim, else `preferred_username`, trimmed and cut to 200
  characters; a direct grant records `CreateAccessGrantRequest.subjectName` (trimmed; longer than 200 returns 400
  `scope_mismatch`). It is not updated later, and grants made before phase 3 have none.

## Errors

Failures are ProblemDetails with a `code` extension from `AccessProblemCodes`: `unknown_role` (400),
`scope_mismatch` (400), `forbidden` (403), `already_granted` (409), `last_facility_admin` (409),
`grant_not_found` (404), `invite_not_found` (404), `invite_unavailable` (409). [Riding teams](#riding-teams) have their own.

## Snapshots and caching

`AccessSnapshotDTO(userId, platformAdministrator, permissions[])` lists `(permission, objectType, objectId)` entries;
a platform entry has no id and covers every object. `Module.Common` (`AddAdministrationAuthorization`) loads it per
request for users without `velotime-admin`, caches the grant part for 30 seconds in the shared module HybridCache under
`AccessCacheKeys.Snapshot(userId)`, and merges the token's realm roles (`AccessRealmRoles`). Access removes that key
after every grant change, and the Redis backplane evicts it on every replica, so changes apply within a request or
two. Service accounts and `velotime-admin` tokens never call Access. When Access is unavailable and nothing is
cached, checks fail closed with 503.

The plan's `AccessGrantsChangedV1` message was not built: the shared cache's backplane already evicts every replica,
so there is no topic or subscription for Access.

## WebUI

The BFF exposes `GET /api/access/me` (snapshot), `GET /api/access/me/grants`, `DELETE /api/access/grants/{id}`,
`POST /api/access/invites/preview` and `POST /api/access/invites/accept` to signed-in users, and
`/api/admin/access/grants` (list, grant to a user picked from `GET /api/admin/access/users?query=&offset=`), `/api/admin/access/invites` (list, create, revoke) and
`GET /api/admin/access/audit?objectType=&objectId=` (the [audit](#audit)) behind `Access.Admin`. The server adds the snapshot to the signed-in user as `velotime_access` claims (`AccessClaims`), so
the WebAssembly client evaluates the same `AccessPolicies`. The coach routes and pages are described under
[Coach access (phase 3)](#coach-access-phase-3).

### Direct grants

Anyone who may invite to an object may also grant directly to an existing account (`POST /api/access/grants`): platform
admins on the platform and any facility, facility admins on their own facility, and riders (the `coach` role) on
themselves. Platform admins still cannot hand out coach access to someone else's data (decision 2), but they may grant
themselves `coach` on any rider without an invite, for testing (see [Coach access](#coach-access-phase-3)). On `/admin/access`
the "Add person" form searches people with `GET /api/admin/access/users?query=&offset=` (`Access.Admin`, 2 to 100
characters, 10 enabled accounts per page from Keycloak's `search` over name, username and email). Results carry the
user id, the Statistics profile name when the caller may resolve it (platform admins) and the Keycloak first and last
name, never the email. `POST /api/admin/access/grants` takes `GrantAccessRequest(userId, role, objectType, objectId?,
expiresAt?)`, checks that the account exists and is enabled, and records its name on the grant. Riders add a coach by
exact email on Account → Privacy instead of searching, so riders cannot browse the user directory.

### User directory

Owner names on the transponder pages (`POST /admin/timing/transponder-owners/resolve`, `GET .../search`), the Access
user search and direct grants, and adding a coach by email read Keycloak's admin API with the frontend's own service account, client `velotime.webui.directory` (realm role
`velotime-user-directory`: realm-management `view-users` and `query-users`, secret `USER_DIRECTORY_CLIENT_SECRET`).
The BFF checks the route's `AccessPolicies` first, so administrators need no Keycloak roles. Without the secret the
lookups fail and sign-in is unaffected.

## Riding teams

Teams of riders who look at the efforts they ride together ([team pursuit plan](../docs/team-pursuit-plan.md)); not the
teams of a challenge. `riding_team` holds the name and two links, `riding_team_person` each stay of a person. Being in the
team is what opens it: there is no role, grant or permission for it, nothing in the snapshot, and platform admins and service
accounts get no access. Every route takes a Keycloak token; personal access tokens are refused.

| Route | Who | Result |
| --- | --- | --- |
| `GET /api/access/teams` | any user | `RidingTeamDTO[]`: the caller's teams by name |
| `POST /api/access/teams` | any user | 201 `RidingTeamDTO`; body `CreateRidingTeamRequest(name, rides)`. The creator manages it, as a rider (`rides`) or a coach |
| `GET /api/access/teams/{id}` | its people | `RidingTeamDTO(id, name, createdAt, role, manages, people[], riderLink, coachLink)`; `role` and `manages` are the caller's, the links are null unless they manage |
| `PUT /api/access/teams/{id}` | its managers | renamed; body `RenameRidingTeamRequest(name)` |
| `DELETE /api/access/teams/{id}` | its managers | 204; everyone's stay ends |
| `POST /api/access/teams/{id}/links/{role}` | its managers | a new `rider` or `coach` link; the old one stops working |
| `PUT /api/access/teams/{id}/people/{userId}` | its managers | body `SetRidingTeamManagerRequest(manages)` |
| `PUT /api/access/teams/{id}/power` | its riders, for themselves | body `ShareRidingTeamPowerRequest(shares)`; 403 for a coach |
| `DELETE /api/access/teams/{id}/people/{userId}` | its managers, or the person themself | 204 |
| `POST /api/access/teams/invite/preview` | any user with a link | `RidingTeamInviteDTO(teamId, name, role, riders, currentRole, full)`; body `AccessInviteTokenRequest(token)` |
| `POST /api/access/teams/invite/accept` | any user with a link | joined; accepting again changes nothing |

- A `rider` is timed and shares; a `coach` only looks. Leaving and coming back, or changing between rider and coach
  (accepting the other link), starts a new stay with a new `joinedAt`.
- A rider shares from the start of the day of `people[].joinedAt`, in the time zone of the facility ridden at, so a team made
  after a practice sees that practice. Nothing from before `people[].sharesAfter` is shared: when the person last stopped being
  one of the team's riders, null if they never did. Someone who leaves and comes back the same day does not share the
  morning again.
- `people[].sharesPower`: the rider shows the team, coaches included, their power on the efforts they share, earlier ones too
  ([power](team-efforts-contract.md#power)). Off until the rider turns it on, for each team; a new stay starts with it off. Nobody else can turn it on or off.
- A link works for several people until it is replaced. Its token is stored as it is, so managers can copy it again. When
  a manager takes someone out, both links are replaced.
- A team keeps at least one manager while anyone else is in it. The last person who leaves deletes it.
- At most 12 riders and 6 coaches in a team, and 20 teams for one person, also when they join several at once.
- `people[].name` is the name in the token when the person joined.
- Someone who is not in the team gets 404 `team_not_found`, whether it exists or not. Other codes: `forbidden` (403),
  `team_name` (400), `unknown_role` (400, a link that is neither rider nor coach), `invite_not_found` (404, unknown or
  replaced link), `team_full`, `team_limit` and `last_team_manager` (409).

## Facility scope (phase 2)

Phase 2 turns the facility grants on. Policies marked *Anywhere* in `AccessPolicies` are entry gates: they open a
route group or page when the permission is held on any facility, and the handler then checks the object.

| Policy | Scope | Permissions | Object check |
| --- | --- | --- | --- |
| `Facilities.Admin` | Anywhere | `facility.manage` | the facility; creating and deleting a facility needs it on the platform |
| `CoursePointTimingLink.Write` | Anywhere | `facility.manage`, `timing.manage` | the facility of the coursepoint |
| `Displays.Admin` | Anywhere | `displays.manage` | the display's facility (and the target when it moves). Any holder may list and upload images; renaming or deleting one needs the platform or every facility whose displays use it |
| `Timing.Installations.Admin` | Anywhere | `timing.manage` | the installation's current facility (and the new one when it moves; a back-dated move also needs every facility whose assignment it overlaps); unassigned installations and creating one need the platform |
| `Timing.View` | Anywhere | `timing.view`, `timing.manage` | loop health and installation reads for the installation's current facility |
| `Transponders.Seen` | Anywhere | `transponders.view` | "Transponders seen here" for one facility |
| `Statistics.Entries.Moderate` | Anywhere | `entries.moderate` | the entry's facility; facility moderators see private riders' entries with the rider hidden (`riderHidden`). `Statistics.Admin` no longer opens entry moderation |
| `Facilities.Subscriptions.Admin` | Platform | `facility.subscription.manage` | switching a facility's Website and Info screens on or off ([facility-subscription-contract.md](facility-subscription-contract.md)); held by platform admins only, no role grants it |
| `Messaging.Admin` | Platform | `messaging.manage` | reviewing, resubmitting and deleting dead-lettered messages of every service (Timing `/api/timing/dead-letters`); held by platform admins only, no other role grants it |
| `BugReports.Admin` | Platform | `notifications.manage` | reading, handling and deleting the bug reports users send (Notifications `/api/admin/bug-reports`); a facility admin's facility-scoped `notifications.manage` does not open them |
| `Facility.Overview` | Anywhere | any facility-scoped permission (`facility.manage`, `displays.manage`, `timing.view`, `timing.manage`, `transponders.view`, `entries.moderate`, `access.manage`, `notifications.manage`, `challenges.manage`) | opens the admin Overview (`/admin`); each card checks its own policy for the chosen facility ([facility admin overview plan](../docs/facility-admin-overview-plan.md)) |
| `Notifications.Admin` | Anywhere | `notifications.manage` | the notice's facility (and the new one when it moves); global notices and notices to one user need the platform ([notifications plan](../docs/notifications-plan.md#facility-notices-issue-213)) |
| `Timing.Admin`, `Transponder.Status.Admin`, `Statistics.Admin` | Platform | unchanged | transponder register, ownerships, rejected passings, definitions and recompute stay platform-wide |
| `Notifications.Send` | Platform | `notifications.send` | sending a notice to one user (`PUT /api/system/notifications/{id}`); held by the `statistics-processor` service role (transponder battery warnings), the `export-api` service role (auto-export "reconnect Strava" notices), the `challenges-api` service role (trophy notices) and platform admins, no other role grants it |
| `Statistics.Sessions.Export` | Platform | `statistics.sessions.export` | reading one rider's own session for export (`GET /api/statistics/export/riders/{riderId}/riding-sessions/{id}`, `…/samples`, `…/device-data`, `…/conditions`); held by the `export-api` service role (client `velotime.export.api`, [session export phase 3](../docs/session-export-plan.md)). The routes also require a service account, so a platform admin's token never opens them |
| `Challenges.Admin` | Anywhere | `challenges.manage` | every facility the challenge counts; challenges at all facilities, and withdrawing a trophy, need the platform ([challenges-contract.md](challenges-contract.md)) |
| `Statistics.Scores.Read` | Platform | `statistics.scores.read` | riders' scores for a period, private riders included (`POST /api/statistics/challenge-scores`, `…/rider-names`); held by the `challenges-api` service role (client `velotime.challenges.api`). The routes also require a service account |

A failed object check returns 403 (object ids are not secret, so there is no 404 masking). Lists are filtered with
`AccessSnapshotDTO.ObjectsWith(permission, "facility")` (null means every facility). Facility pickers in the WebUI
offer only facilities the caller holds the permission on.

The WebUI BFF uses the same gates: `/api/admin/timing/installations` writes need `Timing.Installations.Admin` and its
list (`GET`, Timing `ListManagedInstallations`) `Timing.View`; loop health `Timing.View`; entry list, contributions and
manual invalidation `Statistics.Entries.Moderate` (course-point name resolution any administrator); and
`GET /api/admin/timing/facilities/{facilityId}/transponders-seen?days=` `Transponders.Seen`. That route returns
`TransponderSeenView` rows whose owner is `ownerName` (a public Statistics profile name) or `ownerPrivate: true`, never
a user id or email. Timing `GET /api/timing/passings` (the entry dialog) opens for `transponders.view` or
`entries.moderate` anywhere and checks the facility of every returned passing at its time. Pages read the facilities
from the `velotime_access` claims (`FacilityAccess` in `WebUI.Mud.Client`).

## Coach access (phase 3)

A rider invites a coach from Account → Privacy (a `coach` invite on `rider/{their user id}`); only the rider can
create, list or revoke these, and the coach can leave (revoke their own grant). A coach sees the rider's My riding
pages read-only (decision 5). Platform admins get no coach view without an invite (decision 2), so rider reads check
`AccessSnapshotDTO.HasGrantOn("rider.view", AccessScope.Rider(riderId))`, which ignores platform admin and platform
entries; the rider themself always passes.

A platform admin (the `platform-admin` grant or the `velotime-admin` realm role) may make themselves coach of any
rider without the rider's invite or consent, for testing: `POST /api/access/grants` with `userId` = the admin and
`role` = `coach` (any other subject is still 403). On `/admin/access` this is "Coach a rider" (BFF
`POST /api/admin/access/coached-riders` with `CoachRiderRequest(riderId, expiresAt?)`). It is an ordinary coach
grant: it shows in the rider's coach list and coach history, the rider can remove it, and the admin leaves from
Account → Privacy. Snapshots of realm-role admins now load their Access grants too, so the grant takes effect for them.

Statistics adds rider-scoped reads with the same shapes as the `/me` routes:

| Route | Same as |
| --- | --- |
| `GET /api/statistics/riders/{riderId}/profile` | the rider's profile name and public flag (private or not) as `RiderProfileDTO`, for the coach switcher; 404 without a profile |
| `GET /api/statistics/riders/{riderId}/session-items` | `GET /me/session-items` (read only; no PUT) |
| `GET /api/statistics/riders/{riderId}/items/{statisticsItemId}/session-bests` | `GET /me/items/{id}/session-bests` |
| `GET /api/statistics/riders/{riderId}/personal-bests` (+ `/items/{statisticsItemId}/personal-bests`) | `GET /me/personal-bests` and its per-item top list |
| `GET /api/statistics/riders/{riderId}/riding-sessions` | `GET /me/sessions` |
| `GET /api/statistics/riders/{riderId}/riding-sessions/{id}` (+ `/entries`, `/samples`) | the `/me` session routes |

Anyone else gets 403. Access records a display name for each grant's holder (`subjectName`, from the `name` or
`preferred_username` claim of the token that accepted the invite or, for direct grants, the looked-up account), so
riders see who coaches them without a profile lookup.

### WebUI

The BFF serves the signed-in rider's coach access under `/api/access` (cookie authentication, antiforgery on writes,
`no-store`, not behind `Access.Admin`), always on `rider/{the caller's user id}`:

| Route | Result |
| --- | --- |
| `GET /api/access/me/coaches` | `AccessGrantDTO[]`: live `coach` grants on the caller, newest first |
| `POST /api/access/me/coaches` | 201 `AccessGrantDTO`; body `AddCoachByEmailRequest(email, grantExpiresAt?)`. Grants `coach` on the caller directly to the one enabled account with exactly this email (no link to accept); 404 `access.user_not_found` when none matches, 400 `access.coach_is_self` for the caller's own account, 409 `already_granted` |
| `DELETE /api/access/me/coaches/{grantId}` | 204; revokes one of those grants, 404 `grant_not_found` for any other |
| `GET /api/access/me/coach-invites` | `AccessInviteDTO[]`: open `coach` invites on the caller, newest first |
| `POST /api/access/me/coach-invites` | 201 `AccessInviteCreatedDTO`; body `CreateCoachInviteRequest(grantExpiresAt?)` |
| `DELETE /api/access/me/coach-invites/{inviteId}` | 204; withdraws one of those invites, 404 `invite_not_found` for any other |
| `GET /api/access/me/coach-history` | `AccessAuditView[]`: the [audit](#audit) of `rider/{the caller}` (newest 100), named as on the admin route; the object never comes from the request |

A coach leaves with the existing `DELETE /api/access/grants/{id}` on a grant from `GET /api/access/me/grants`. The
session reads mirror the `/api/me` session routes under `/api/riders/{riderId}` (`sessions`, `sessions/{id}`,
`sessions/{id}/entries`, `sessions/{id}/entries.csv`, `sessions/{id}/samples`, `items/{statisticsItemId}/session-bests`,
`personal-bests`, `items/{statisticsItemId}/personal-bests`, `session-items`, plus `profile`), GET only, forwarding the Statistics 403 and 404. Pages take the coached riders from
`AccessSnapshotDTO.CoachedRiders()` over the `velotime_access` claims; Account → Privacy (`/profile?tab=privacy`)
holds "Coaches" and "Riders I coach", and My sessions carries the rider as `?rider={id}`. The accept page names no
rider before accepting ("coach for a rider"); after a coach invite, Continue opens `/sessions?rider={riderId}`. A grant
by email records the Keycloak account's first and last name (else its username, at most 200 characters) as
`subjectName`, which `/admin/access` shows when the holder has no Statistics profile name.

## Cleanup (phase 4)

### Statistics profile privacy

The generic Statistics profile reads no longer reveal private profile names (decision 2: platform admins see private
riders only in existing admin tools):

| Route | Who sees what |
| --- | --- |
| `GET /api/statistics/profiles` (`GetAllStatsProfiles`) | public profiles plus the caller's own; every profile for service accounts and holders of `statistics.definitions.manage` on the platform (platform admins) |
| `GET /api/statistics/profiles/{userId}` (`GetStatsProfileById`) | a public profile for any signed-in user; a private one only for its owner, a coach of that rider (`HasGrantOn("rider.view", Rider(userId))`), a platform `statistics.definitions.manage` holder or a service account, otherwise 404 (as if it did not exist) |
| `POST /api/statistics/profiles/public-names` (`ResolvePublicProfileNames`) | any signed-in user; body `ResolvePublicProfileNamesRequest(userIds)` with at most 200 non-empty ids (400 otherwise); returns `PublicProfileNameDTO(userId, profileName)[]` for the public profiles among them, in no particular order. Users without a profile or with a private one are left out, whoever asks |

"Transponders seen here" in the BFF resolves owner names with `ResolvePublicProfileNames` (batches of 200); an owner
it does not return is "Private rider", and so is every owner of a batch that fails.

### Audit

`GET /api/access/audit` (`ListAccessAudit`) lists the changes to the access on one object for the callers who may list
its grants (`AccessService.CanView`: platform admins on the platform and on every facility, a `facility-admin` on their
facility, only the rider on `rider/{their id}`; anyone else 403 `forbidden`). `objectType` defaults to `platform` and
follows the same object rules as the grant list (400 `scope_mismatch`); a `limit` outside 1 to 200 is also 400
`scope_mismatch`. There is no audit table: the events are derived from the kept `grant` and `invite` rows.

`AccessAuditEventDTO(at, kind, role, objectType, objectId, actorId, subjectUserId?, subjectName?, grantId?, inviteId?)`,
with `kind` from `AccessAuditKinds`:

| `kind` | `at` | `actorId` | `subjectUserId`, `subjectName` | ids |
| --- | --- | --- | --- | --- |
| `granted` | `grantedAt` | who granted: the platform admin for a direct grant, the invite's creator for an accepted invite | the holder and the name recorded on the grant | `grantId`; `inviteId` when the grant came from an invite (otherwise it was direct) |
| `revoked` | `revokedAt` | who revoked it (someone other than the holder, or the granter when an expired grant was replaced) | the holder | `grantId`, `inviteId` |
| `left` | `revokedAt` | the holder, who revoked their own grant | the holder | `grantId`, `inviteId` |
| `invite_created` | `createdAt` | the invite's creator | none | `inviteId` |
| `invite_revoked` | `revokedAt` | who withdrew it | none | `inviteId` |
| `invite_accepted` | `acceptedAt` | the invitee | the invitee and the name recorded on the resulting grant | `inviteId`, `grantId` |

Events are ordered by `at`, newest first; at the same instant the later step comes first (an end, then `granted`, then
the invite step). Expiry is not an event (an ended grant simply drops out of the snapshot). Names are only the
recorded `subjectName`; the API never returns emails.

The BFF route `GET /api/admin/access/audit?objectType=&objectId=` (`Access.Admin`, `no-store`) forwards with the user's
token (the newest 100 events; Access's 400 and 403 pass through with their `code`) and returns `AccessAuditView(event,
actorName, subjectDisplayName)` rows (`IAccessAdministrationService.ListAuditAsync`). Each name is the person's
Statistics profile name when the caller may resolve owner profiles (`Transponder.Status.Admin`, as for the grant list),
else a `subjectName` recorded for that person in the same history, else null; never an email. `/admin/access` shows the
audit of the selected scope under "Access history" (loaded when opened and again for each scope), and Account → Privacy
shows the rider's own as a collapsible "Coach history" through `GET /api/access/me/coach-history` (any signed-in rider,
only their own object). Both show the time in the browser's zone, the localized kind (a grant says "via invite" when it
has an `inviteId`, else "directly"), the role and the names, "Unknown user" for an unnamed person, and never ids.

### Timing reads and removed routes

The last anonymous Timing reads now need any authenticated caller, users and service accounts alike, with no named
policy (`.RequireAuthorization()`); anonymous callers get 401:

| Route | Callers |
| --- | --- |
| `GET /api/timing/installations` (`?facilityId=`) | WebUI BFF `GET /api/facilities/{id}/installations`, `GET /api/timing/installations`, `GET /api/admin/lookups/installations`, all signed-in routes, with the user's token |
| `GET /api/timing/installations/{id}` | WebUI BFF `GET /api/timing/installations/{id}` (signed in), with the user's token |
| `GET /api/timing/installations/{id}/facility-assignments` (`GetInstallationFacilityAssignments`) | the Statistics processor, with its `velotime.statistics.processor` client-credentials token; WebUI BFF `GET /api/admin/timing/installations/{id}/facility-assignments` (`Timing.Installations.Admin`), with the user's token |

Removed, with no remaining caller: `GET /api/timing/agents` and `GET /api/timing/agents/{id}` (duplicates of the
installation reads), and the raw sample lists that exposed transponder ids to anyone: Timing `GET /api/timing/sample`,
Statistics `GET /api/statistics/sample` (with `GetSamplesRequest`, `GetSamplesResponse` and its `SampleDTO`), the BFF
`GET /api/statistics/samples` and the `/admin/timing/samples` page. Rider-session samples
(`/me/sessions/{id}/samples`, `/riders/{riderId}/riding-sessions/{id}/samples`) and the entry contributions used for
moderation are separate features and stay.

### Requirement tests

The permission matrix (`src/Module.Access.Api.Test/AccessPermissionMatrixTests.cs`) writes out, for every catalogue
role on its scope, `velotime-admin`, the service realm roles, a plain user and an anonymous caller, which named
policies pass and what `Has` answers on facility F, another facility, the platform, rider R and another rider, plus
`HasGrantOn("rider.view", Rider(R))`. It runs through Access's grant expansion and the server authorization pipeline,
and its expectations are literal, so a change to the role catalogue or the policy table fails it until this contract
and the matrix are updated together. Each API test project and `VeloTime.Platform.Test` (the WebUI host) also has an
endpoint inventory (`EndpointAuthorizationTests`, `src/TestSupport/EndpointAuthorizationInventory.cs`): every route
must carry authorization metadata unless it is in that host's explicit list of public routes, and a route with an
`admin` segment can never be public. The lists hold only the health probes, the development OpenAPI document and the
intentionally public reads (public statistics, notices, info screens and the BFF's public facility and layout
reads); the Timing API has no public route beyond the probes and the OpenAPI document.

## Personal access tokens

Phase 5 of [docs/live-rider-feed-plan.md](../docs/live-rider-feed-plan.md): tokens riders create for their own apps
and scripts, used instead of signing in with Keycloak. Model `PersonalAccessToken` (table `access.personal_token`).

- **Format:** `vt_pat_<id>_<secret>`: the token id as 32 hex digits and a 32-byte random secret in base64url
  (`PersonalTokenFormat`). Only the SHA-256 of the secret is stored; the value is shown once, on creation.
- **Fields:** name (1 to 64 characters), scopes, optional end (`expiresAt`, must be in the future), created, last
  used, revoked. Revoked rows are kept.
- **Scopes** (`PersonalTokenScopes`), for the owner's own data and riders who granted the owner `rider.view`:
  - `live:read`, the default: the live stream and live session reads (api/rider-sessions-contract.md "Live").
  - `mcp:read`: what the VeloTime MCP server reads for AI assistants (docs/mcp-server-plan.md): the Statistics
    `/riders/{riderId}/...` reads (sessions, results, samples, sets, personal bests, trends, conditions),
    `/riders/{riderId}/live/session` and `/me/coached-riders`; not the live streams or `/me/live/session`. The MCP server accepts only tokens with this scope.

  A token may carry both. Unknown scopes are 400.
- **Limit:** 10 live (not revoked, not ended) tokens per account; one more is 409 `token_limit`.
- **Signing in:** a bearer starting `vt_pat_` goes to the `PersonalToken` scheme (Module.Common
  `PersonalTokenAuthentication`), any other to the Keycloak JWT scheme. A malformed, unknown, revoked or ended token
  is 401. A token that could not be checked (Access unreachable, timed out or answering an error, with no cached
  answer) is 503 with `Retry-After` and no `WWW-Authenticate`, so clients keep the token and retry. The principal has `sub` set to the owner, one `scope` claim per scope and `velotime_token_id`.
- **Where tokens work:** only on endpoints marked `AllowPersonalToken(scope)`; `UsePersonalTokenScopes` answers 403
  (`WWW-Authenticate: Bearer error="insufficient_scope"`) everywhere else. In Access that is `GET /me/snapshot`
  (`live:read` or `mcp:read`, so services can check the owner's grants with the same bearer) and `GET /me/token`. Tokens cannot
  list, create or revoke tokens, or reach grants, invites or the audit.
- **Resolution in services:** `HttpPersonalTokenResolver` calls `GET /api/access/me/token` with the token and
  caches the answer for 30 seconds under `AccessCacheKeys.PersonalToken(tokenId)`, with the secret's hash so only the
  same value matches. Revocation evicts that key through the cache backplane, so a revoked token stops at once.
- **Use:** Access records `lastUsedAt` when it resolves a token, at most once a minute. With the 30-second cache in
  services, it is accurate to about a minute.
- **Audit:** the owner's rider object (`GET /api/access/audit?objectType=rider&objectId=<owner>`) also lists
  `token_created`, `token_used` (the latest use) and `token_revoked`, with `tokenId`, `tokenName` and the scopes as
  `role`. The WebUI's coach history leaves them out; the token list shows the same times.
- **WebUI:** Account, Security lists, creates (name and optional end date) and revokes tokens through the BFF
  (`/api/access/me/tokens`, antiforgery on writes). The value is shown once with a copy button.

