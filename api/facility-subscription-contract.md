# Facility subscription contract

Manual facility subscriptions, phase 1 of [docs/facility-subscription-plan.md](../docs/facility-subscription-plan.md).
Facilities owns the record; every reader of facility data caches the visibility snapshot.

## Features

| Feature | Meaning | Rule |
| --- | --- | --- |
| `website` | The facility's timing data is visible in VeloTime. | none |
| `displays` | The facility's info screens show content. | In effect only while `website` is; can only be switched on while `website` is in effect. |

A feature is in effect when it is active and `validUntilUtc` is empty or in the future. A facility with no row for a
feature has it off. Existing facilities were migrated with both features on; new facilities start with both off.
Switching `website` off keeps the `displays` row as it is, so switching `website` on again restores both.

## Routes (Facilities API)

| Route | Authorization | Response |
| --- | --- | --- |
| `GET /api/facilities/subscriptions` | anonymous | `FacilityVisibilitySnapshot`: facilities with `website` in effect, with `displays` and both end dates |
| `GET /api/facilities/facility/{id}/subscription` | `Facilities.Admin` plus `facility.manage` on the facility | `FacilitySubscriptionDTO`: both features (`active`, `inEffect`, `validUntilUtc`, `note`, `changedBy`, `changedAtUtc`, `version`) and the last 100 changes, newest first; 404 for an unknown facility |
| `PUT /api/facilities/facility/{id}/subscription/{feature}` | `Facilities.Subscriptions.Admin` (`facility.subscription.manage` on the platform, platform admins only) | body `SetFacilitySubscriptionRequest(active, validUntilUtc?, note?, version)`; 200 with the updated `FacilitySubscriptionDTO` |

`PUT` refusals carry a stable `code` in the problem details:

| Status | `code` | When |
| --- | --- | --- |
| 400 | `unknown_feature` | feature is not `website` or `displays` |
| 400 | `valid_until_in_past` | switching on with an end date that has passed |
| 400 | `note_too_long` | note over 500 characters |
| 404 | | unknown facility |
| 409 | `website_required` | switching `displays` on while `website` is not in effect |
| 409 | `version_conflict` | `version` is not the stored one (0 for a feature never set) |

The WebUI BFF proxies these as `GET /api/admin/facilities/visibility`, `GET /api/admin/facilities/{id}/subscription`
and `PUT /api/admin/facilities/{id}/subscription/{feature}` with the same policies.

## Caching

Readers use `IFacilityVisibility` (`services.AddFacilitiesClient(); services.AddFacilityVisibility();`), which caches the
snapshot in HybridCache under `velotime:facilities:subscriptions:v1` for at most 60 seconds. Facilities removes that key
after every change, and the backplane reaches every replica. End dates travel in the snapshot and are checked against
the clock on every read, so a cached copy never shows a feature past its end. A failed read is not cached.

Nothing checks the snapshot yet; phases 2 and 3 gate Statistics reads and info screens with it. Ingestion and
statistics processing never check it.
