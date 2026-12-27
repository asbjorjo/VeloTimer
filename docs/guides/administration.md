# Administration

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

## Dead-lettered messages

`/admin/dead-letters` ("Undelivered messages", policy `Messaging.Admin`, platform admins only) lists the messages
Service Bus set aside after their handler refused them or failed on every delivery, so nobody needs the Azure portal.
It covers every subscription in `topology.json`, of all services. The per-agent control subscriptions are left out:
an old pause or replay command must not reach an agent again.

- **Reviewing** only peeks. The list gives message, origin, reason and time; opening a message shows its body, its
  properties and the full error description. Counts stop at 50 ("50+"). A subscription the environment does not have,
  such as the replay lanes in development, counts as empty. One queue that cannot be read says so without hiding the
  others.
- **Resubmit** sends the message to its topic again with the same ID, session and properties, then removes it from the
  dead-letter queue. Every subscription whose filter matches gets it, not only the one that failed; the handlers are
  idempotent, so that is safe. Fix the cause first, otherwise the message comes back.
- **Delete** removes the message for good. See the
  [Statistics runbook](../statistics-operations-runbook.md#messages-are-dead-lettered) for what to do about its data.

Service Bus cannot fetch one message by number. Resubmit and delete therefore read the queue from its oldest message
(at most 300 per request, to stay well below the namespace's throttling limit) and give the others back, which raises
their shown delivery count. When the page reports fewer messages done than selected, repeat the action; messages far
back in a long queue come within reach once the older ones are handled. Each action is logged by the Timing API at
Information level with the user ID and message identity, never the body.

The Timing API serves this on `/api/timing/dead-letters`. Its Service Bus identity needs **Azure Service Bus Data
Receiver** besides Data Sender (with a connection string: Listen and Send); without it the page says so.

## Facility subscriptions

Platform admins switch each facility's paid features, **Website** and **Info screens**, on or off from the
Subscription action on the admin Facilities page, with an optional last day and a note; the list shows both as
status chips, and facility admins can read but not change them. Info screens need Website. Agents keep sending
passings while a feature is off. See [api/facility-subscription-contract.md](../../api/facility-subscription-contract.md)
and [docs/facility-subscription-plan.md](../facility-subscription-plan.md). After deploying phase 1 every existing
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

## Transponders seen here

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

## Times left off leaderboards

`/admin/leaderboard-exclusions` (policy `Facilities.Admin`, `facility.manage` on the facility; linked from the facility card
on the Overview) lists periods whose times stay off leaderboards and the Hall of Fame: races, derny sessions the loops
missed, and other periods with a reason. Dates and times are the facility's own. Saving queues a recompute of the period
(trigger "Period left off leaderboards changed" under Statistics, Recompute); marks and leaderboards follow when it has
run. Riders keep the times in their sessions and personal bests, with a badge, and the session page shows the reason. See
[the contract](../../api/statistics-leaderboard-exclusions-contract.md).

## Transponder Status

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
composite-role updates described in [access control](access-control.md), followed by a fresh sign-in.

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
[docs/loop-health-plan.md](../loop-health-plan.md).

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
[api/conditions-contract.md](../../api/conditions-contract.md#facility-sensors).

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
