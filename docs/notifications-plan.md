# Plan: notifications rewrite for a smoother reader experience

Status: approved by the owner 2026-11-29 (all recommendations accepted). Supersedes the design described in
`docs/notifications-platform.md`, which is rewritten in phase 4.

## Summary

Rewrite Notifications as a small, read-mostly announcements feature. It keeps today's functions (admin-authored
notices in English and Norwegian Bokmål, audience targeting, scheduling, per-user hiding) and drops most of the
machinery around them.

Today the feature is about 4,000 lines of production code and 3,750 lines of tests across an API, a processor, a
migration job, a Service Bus topic, a Redis fan-out, a SignalR hub and a JavaScript fetch module. Most of the error
states a reader sees come from that machinery, not from anything the reader did.

Target:

- One GET returns the full list of active notices for the viewer. No paging, no snapshot tokens.
- The list is rendered during prerender, so nothing jumps after first paint.
- Readers get a bell with a badge in the app bar. Warnings and errors also show as a slim banner.
- Hiding is one X button. Signed-in hides are stored on the server; anonymous and "this browser session" hides go in
  a cookie. No browser storage.
- Readers never see a notification error. Failures are logged and retried quietly; the last good list stays.
- The processor, outbox, scheduled-work table, Service Bus topic, Redis fan-out, SignalR hub, Data Protection key
  ring and Keycloak `sid` dependency are removed.
- Alpha stance: the `notifications` schema is dropped and recreated; existing notices and dismissals are deleted.

## Problems in the current implementation

### Errors the reader cannot fix

| Message shown | Cause | Reader can fix? |
|---|---|---|
| Notifications could not be updated. Nothing was dismissed. Please retry. | Any BFF/API/database hiccup on the background load | No |
| Live notification updates are reconnecting. Scheduled checks continue. | SignalR or Redis subscription drop | No |
| The notification list changed repeatedly. The previous complete list is retained. | Snapshot revision moved between pages | No |
| Sign in required / No permission | Expired cookie; the BFF refuses to fall back to the public list | Only by signing in again |
| Sign out and sign in again to establish a notification login session. | Keycloak token lacks `sid` | Not really (Keycloak config) |
| Tab storage is unavailable. Enable session storage and retry. | `sessionStorage` blocked | Barely |
| This notification is no longer available. Refresh and retry. | Notice ended between load and click | No, and nothing to do |

The admin editor's validation errors are actionable but are shown after a round-trip as one generic alert, not on
the field.

### UI disruption

- `NotificationsHost` sits above `@Body` in `MainLayout`; its loading text and alerts push page content down.
- Notices are MudBlazor snackbars with `RequireInteraction` and no close icon; one at a time ("N more queued").
- The snackbar is removed and re-added when queue count, culture, display settings or session capability change.
- Nothing renders during prerender, so notices pop in after interactivity starts.
- Every severity interrupts the same way.
- Up to three scope buttons per notice ("Hide for this login", duration, permanent).

### Accidental complexity

- Revision-checked snapshot paging with Data Protection-encrypted continuation tokens, repeatable-read transactions
  and a singleton revision row, for a list that rarely holds more than five items. The client drains all pages.
- Change delivery: refresh outbox, processor polling every 0.25 s, Service Bus topic, WebUI consumer, SignalR
  broadcast plus a separate Redis channel for server circuits. A scheduled-work table with leases and generations
  emits refreshes at start, end and snooze expiry, which the client can compute from the dates.
- Session dismissal depends on a Keycloak `sid` claim that is not guaranteed.
- The reader client uses its own JavaScript `fetch` module with custom `X-VeloTime-*` headers instead of the shared
  `HttpClient` + `BffAntiforgeryHandler`.

## Storage: cookies and server state, no browser storage

| Who / how long | Today | New |
|---|---|---|
| Signed-in, "don't show again" or "hide for a day" | Server table `account_dismissal` | Server table `notice_hide` |
| Signed-in, "this browser session" | Server table keyed by Keycloak `sid` | Session cookie `vt_hidden_session` set by the BFF |
| Anonymous | `sessionStorage`, per tab, via JS interop | Persistent cookie `vt_hidden`, about 30 days |

The cookies hold only notice ids, the option and when it was hidden, pruned to active notices. The BFF reads it when
serving the active list, so the prerendered first paint is already correct. `SameSite=Lax`, `Secure`, `HttpOnly`.
It stores a choice the visitor made, so it is strictly functional and needs no consent banner.

## UX rules

### Presentation

| Severity | Bell + badge | Banner under app bar | Hide options |
|---|---|---|---|
| Info | Yes | No | X = hide for good |
| Warning | Yes | Yes | X = hide for good; menu: hide for a day |
| Error (outage, closed track) | Yes | Yes | X = hide for this browser session only |

- The bell opens a popover listing all active notices, with full text. Hidden notices stay listed, greyed, with
  "Show again". This replaces the profile page's "Show notifications again" section.
- Notices hide themselves once the reader has seen them (added 2026-12-01, no click on hide needed). Opening the
  bell counts every listed notice as seen; a banner counts as seen after it has been on screen for 5 seconds in a
  visible tab. A seen notice is hidden with its severity's default option (the X: for good, or for the browser session
  for errors) and saved at once, so the next page load no longer shows it, but it stays on screen until the reader
  moves on: closing the bell or navigating to another page. A notice the reader shows again is not auto-hidden again
  in that tab. Never during prerender.
- At most one banner row; with several, the most severe shows with "+N more", which opens the bell.
- Banners are part of the prerendered first paint. A notice that starts later appears in a reserved slot under the
  app bar, never above page content.
- Fits the UI redesign proposal: bell in the new app bar, banner colours from the shared `StatusChip`.

### Errors

- List load fails: keep the last good list (or nothing on first load), log, retry with backoff from 5 s to 5 min.
  No alert, no Retry button.
- Hide fails: hide in the UI at once and retry in the background. If it still fails, the notice may reappear on a
  later page load. No message.
- Hiding a notice that ended or vanished counts as success.
- Expired sign-in: the list silently falls back to the anonymous view; the app's normal sign-in handling deals with
  the cookie.
- Admin editor: the same validation rules as the server (shared from the Interface project) run in the form and are
  shown on the field. The server returns `ValidationProblem` keyed by field. A version conflict shows "Someone else
  changed this notice" with "Load their version" or "Save mine over theirs", keeping the draft visible. A server
  outage is shown to admins, who can retry; a failed save keeps the draft.

## Architecture

### Data model (fresh schema)

- `notice`: id, version, English and Norwegian Bokmål title and body, severity, audience (everyone, signed-in, role,
  user), starts at, ends at (null = open-ended), created/updated at. "End now" sets ends at to now.
  A role audience names a role from the Access catalogue (`AccessRoles`); it reaches readers whose Access grants
  amount to that role on some object (`AccessRoles.HeldBy`; `velotime-admin` holds every platform role). A user
  audience is the realm issuer and the user's id; the editor fills both from a user search.
- `notice_hide`: issuer, subject, notice id, hidden until (null = for good), hidden at. One row per person and
  notice; "Show again" deletes it.
- Removed: `account_dismissal`, `session_dismissal`, `scheduled_work`, `refresh_outbox`, `snapshot_revision`, and the
  per-notice dismissal policy columns. Hide options follow severity.

### API (internal, existing Keycloak auth)

| Route | Purpose |
|---|---|
| `GET /api/notifications/active` | Notices active now or starting within 24 h for the caller, each with the caller's `hiddenUntil`, plus `nextChangeAt`. Unpaged, capped at 50 with a logged warning. |
| `PUT /api/notifications/{id}/hide` | Body `{ "for": "good" \| "day" \| "session" }` (session is handled by the BFF cookie). Idempotent; unknown or ended notice returns 204. |
| `DELETE /api/notifications/{id}/hide` | Show again. Idempotent. |
| `GET/POST/PUT /api/admin/notifications`, `POST .../{id}/end` | Admin CRUD, unpaged list, `ValidationProblem` with field errors, 409 on version conflict. |

Returning notices that start within a day lets the client show them at the exact start time without a push.

### WebUI

- BFF: the same `/api/notifications/*` routes, proxied with the user token when signed in. For anonymous visitors
  and session-only hides it reads and writes the hide cookies and merges them into the result. It sets an ETag on
  the active list and answers 304 when it is unchanged. No custom headers and no
  refusal to fall back to the public list.
- Client: `NotificationsHttpService` on the shared `HttpClient` with `BffAntiforgeryHandler`. `notifications.js` is
  deleted.
- `NotificationsState` (scoped): holds the list, computes visibility from the dates, raises one change event. Seeded
  from prerender through `PersistentComponentState`.
- Components: `NotificationBell` (app bar), `NotificationBanner` (slot under the app bar), admin page.
  `NotificationsHost`, `NotificationSnackbar` and `NotificationDismissals` are deleted.
- Refresh: timer at the next start or end, poll every 2 minutes with ETag, refresh when the tab becomes visible. The
  admin's own tab refreshes after a save. No push.

### Removed from the platform

- `Module.Notifications.Processor` (and tests), its AppHost entry and Helm deployment.
- The `velotime-notifications` topic and `webui-notifications` subscription in `topology.json` and the infra repo's
  dev topology patch.
- WebUI's Service Bus consumer, `NotificationsHub`, the SignalR Redis backplane registration,
  `NotificationRefreshFanout` and its Redis channel.
- The Data Protection key ring `velotime:notifications-api:dataprotection-keys` and the API's Redis dependency.
- The Keycloak `sid` requirement.

## Phases

Stacked PRs into `v2`, each deployable on its own.

1. **Backend rewrite.** `notice` and `notice_hide` model, one fresh initial migration that drops the old
   `notifications` schema, new endpoints, validation shared from the Interface project. Delete the processor project,
   outbox, scheduled work, snapshot service and Data Protection setup. Rewrite the API tests. The WebUI is adapted
   just enough to compile and keep working against the new contract.
2. **WebUI reader experience.** `NotificationsHttpService`, BFF cookie handling, `NotificationsState` with prerender
   persistence, bell and banner, polling and timers. Delete `NotificationsHost`, the snackbar, `notifications.js`,
   the profile-page dismissal list, the hub, fan-out and Service Bus consumer.
3. **Admin editor.** Field validation, live preview of banner and bell in both languages, simpler conflict handling,
   no policy editor.
4. **Platform cleanup.** Topology, AppHost, Helm values, infra repo (topic, subscription, processor deployment), and
   a rewritten `docs/notifications-platform.md`. Infra PR lands together with this phase.

All four phases are done. The topology job does not delete undeclared topics, so the unused
`velotime-notifications` topic is removed from the Service Bus namespace by hand once (see
[notifications-platform.md](notifications-platform.md)).

## Decisions (owner, 2026-11-29)

- Rewrite rather than fix in place.
- Live updates by polling (2 minutes, ETag) plus timers and tab-focus refresh; no push.
- Hide options per severity; no per-notice dismissal policy.
- Render notices during prerender, for anonymous visitors too.
- Delete existing notices and dismissals on deploy.
