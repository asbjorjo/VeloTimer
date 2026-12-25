# Statistics entry contribution API contracts

These administrative endpoints expose entry-window sample contributions from Statistics
and time-window passings from Timing. Each service queries only its own database.
Results are window matches, not persisted provenance; later requests may include
late-arriving rows. Timestamps use UTC offsets and quantities use base SI units.

## Statistics entry samples

`GET /api/statistics/admin/entries/{id:guid}/samples`

Operation ID: `GetAdminStatisticsEntrySamples`. Requires `entries.moderate` on the
entry's facility (see [Entry moderation scope](#entry-moderation-scope-access-control-phase-2)).
An unknown entry returns 404, another facility's entry 403. This administrative
endpoint includes entries regardless of privacy or linkage status.

The entry supplies the authoritative transponder and inclusive time bounds. A sample
matches when its transponder equals the entry transponder, `Sample.TimeStart >=
entry.TimeStart`, and `Sample.TimeEnd <= entry.TimeEnd`. Results sort by `TimeStart`,
`TimeEnd`, then UUID `Id`. At most 501 matches are fetched; at most 500 are returned,
with `Truncated` true only if another match exists. No caller-supplied identity/window
or facility filter applies.

Contracts in `VeloTime.Module.Statistics.Interface.Data`:

```csharp
AdminStatisticsEntrySamplesDTO(
    Guid EntryId, Guid TransponderId,
    DateTimeOffset TimeStart, DateTimeOffset TimeEnd,
    IReadOnlyList<AdminStatisticsSampleDTO> Samples, bool Truncated)

AdminStatisticsSampleDTO(
    Guid Id, DateTimeOffset TimeStart, DateTimeOffset TimeEnd,
    Guid CoursePointStartId, Guid CoursePointEndId,
    double DistanceMetres, TimeSpan Duration, double? SpeedMetresPerSecond,
    Guid FacilityId)
```

Speed is null for NaN or infinity. A returned sample with nonfinite distance produces a
logged 409 ProblemDetails response; it is not replaced with a fabricated value or
serialized as a nonstandard JSON number. Duration is the stored `TimeSpan`, serialized
as a constant-format string. Course-point and facility IDs are identifiers, not names.
Successful, 404, and 409 handler responses set `Cache-Control: no-store`.

## Entry moderation scope (access-control phase 2)

The `/api/statistics/admin/entries` group (`ListAdminStatisticsEntries`,
`GetAdminStatisticsEntrySamples`, `SetStatisticsEntryManualInvalidation` and the
[review operations](#manual-decision-reviews)) is behind
`Statistics.Entries.Moderate`, an entry gate that opens for `entries.moderate` on any
facility (`facility-admin`, or `platform-admin` / `velotime-admin` on the platform); see
[access-contract.md](access-contract.md#facility-scope-phase-2). `Statistics.Admin`
(statistics definitions) no longer opens these routes. Each handler checks the entry's
stored `FacilityId`:

- The list returns only entries at facilities the caller moderates, combined with the
  `facilityId` filter (another facility yields an empty page, not 403).
- Samples and manual invalidation answer 403 (bodyless) for an entry at another facility,
  after the 404 for an unknown entry.
- Private riders (decision 2 in [the plan](../docs/access-control-plan.md#decisions)):
  only platform moderators see who rode a private rider's entry. For callers who moderate
  only some facilities, such entries are listed with `statsProfileUserId` and
  `profileName` null and `riderHidden: true` (`AdminStatisticsEntryDTO.RiderHidden`,
  default false). The same masking applies to the manual-invalidation response.

## Manual decision reviews

A recompute that changes or removes a manually invalidated entry records the decision as a review
([plan §5.4](../docs/replay-safe-statistics-plan.md)). Both operations are in the `/api/statistics/admin/entries`
group: they need `entries.moderate` on the review's facility and set `Cache-Control: no-store`.

`GET /api/statistics/admin/entries/reviews` (`ListManualDecisionReviews`) returns open reviews, newest first
(`CreatedAtUtc`, then `Id`, descending), at facilities the caller moderates. Optional filters: `facilityId`,
`statisticsItemId`, `statisticsItemConfigId`, `transponderId`, and `from` (inclusive) and `to` (exclusive) on the
reviewed entry's completion time. `pageSize` is 1-100, default 20. Pass `next` as `cursor` for the following page; it is
null on the last. Invalid values return 400.

- `outcome` is 0 (removed) or 1 (changed). The measurement, `changedByUserId`, `changedAtUtc` and `note` are a snapshot
  from before the recompute. Item and configuration fields are null when they have been deleted since.
- `currentEntry` is the entry with the reviewed ID when it still exists, otherwise the entry of the same configuration and
  transponder that overlaps the reviewed one the longest. It is null when there is none, or when it is at a facility the
  caller does not moderate.

`PUT /api/statistics/admin/entries/reviews/{id:guid}/resolution` (`ResolveManualDecisionReview`) takes
`{ resolution, entryId }` and returns 204. `resolution` is required; a body without it returns 400:

- `0` (dismissed), without `entryId`: closes the review and changes no entry.
- `1` (re-applied), with the `entryId` the moderator saw: also marks that entry manually invalid, with the original note
  and the caller as actor, as `SetStatisticsEntryManualInvalidation` does.

It returns 404 for an unknown review, 403 when the review or the entry is at another facility, and 409 when the review is
already resolved, or the entry no longer replaces the reviewed one or is already manually invalidated. A resolved review
is kept with its resolution, actor, time and entry, but is no longer listed.

## Timing passings

`GET /api/timing/passings?transponderId={uuid}&from={utc}&to={utc}`

Operation ID: `GetTransponderPassings`. Requires `transponders.view` or
`entries.moderate` on any facility (or the platform), and then one of them on the
facility of **every** returned passing, taken at the passing's time (an unassigned
installation is the platform's); otherwise 403. A facility
moderator therefore loads the entry dialog's passings for entries at their facility.
Transponder ownership alone does not grant access.

All three query parameters are mandatory, single-valued, and case-sensitive.
`transponderId` is a nonempty D-format UUID. Bounds use
`yyyy-MM-ddTHH:mm:ss[.1-to-7-fractional-digits]Z` or explicit `+00:00`; encode `+` as
`%2B` in raw query strings. Date-only, offsetless, nonzero or unknown (`-00:00`)
offsets, empty fractions, malformed or missing values, duplicates, and unsupported
parameters return 400 ValidationProblem. Bounds require `from <= to` and a window no
longer than seven days; equal bounds and exactly seven days are valid. Precision is
validated before querying. Since PostgreSQL parameters have microsecond precision, the
lower query bound is rounded inward to exclude passings before the requested `from`; the
response echoes the original UTC bounds.

Passings match the exact transponder and inclusive `Passing.Time` bounds. Results sort
by `Time`, then UUID `Id`; at most 501 are fetched and 500 returned, with accurate
`Truncated`. Timing-point and installation descriptions are projected from current
records in SQL. An unknown transponder or no matches returns a genuine empty list.
Successful and validation handler responses set `Cache-Control: no-store`.

Contracts in `VeloTime.Module.Timing.Interface.Data`:

```csharp
TransponderPassingsDTO(
    Guid TransponderId, DateTimeOffset From, DateTimeOffset To,
    IReadOnlyList<PassingDTO> Passings, bool Truncated)

PassingDTO(
    Guid Id, DateTimeOffset Time,
    Guid TimingPointId, string TimingPointDescription,
    Guid InstallationId, string InstallationDescription,
    Guid FacilityId, bool LowBattery, bool LowStrength, bool LowHits)
```

Passing flags are recorded values; descriptions reflect current Timing point and
installation descriptions. No interpretation or unit conversion is applied.

## Generated clients

The generated client interfaces expose:

```csharp
// VeloTime.Module.Statistics.Client.IStatisticsClient
Task<AdminStatisticsEntrySamplesDTO> GetAdminStatisticsEntrySamplesAsync(
    Guid id, CancellationToken cancellationToken);

// VeloTime.Module.Timing.Client.ITimingClient
Task<TransponderPassingsDTO> GetTransponderPassingsAsync(
    Guid transponderId, string from, string to, CancellationToken cancellationToken);
```

Each method also has an overload without a cancellation token. Generated DTOs are in
their respective Client namespaces, distinct from Interface records. The generated
Duration is a string and must be parsed with invariant `TimeSpan` constant format;
response timestamps are `DateTimeOffset`.

Timing bounds remain required strings in OpenAPI so NSwag preserves UTC offsets and
fractional precision. Consumers should format authoritative UTC bounds with
`ToString("O", CultureInfo.InvariantCulture)`; generated HTTP clients encode query
parameters as needed. Do not convert timestamps to browser-local time.
