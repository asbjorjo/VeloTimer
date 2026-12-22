# WebUI notifications

How readers see notices. The plan is [docs/notifications-plan.md](../../../docs/notifications-plan.md); the
Notifications API is described in [Module.Notifications.Api](../../Module.Notifications.Api/README.md).

## What the reader sees

- A bell in the app bar with a badge counting active notices the reader has not hidden. It opens a panel listing
  every active notice in full; hidden ones stay listed, greyed, with "Show again".
- A banner row under the app bar (`NotificationBanner`) for the most severe active warning or error, with "+N more"
  to open the bell. Info notices never show a banner.
- Hide options follow severity (`NotificationHideOptions.For`): info hides for good, warning for good or for a day,
  error until the browser closes. The banner's X is the first option; a warning's menu offers the day.
- Facility notices (issue #213): the list holds global notices plus the notices of the page's facility (from the URL:
  the `facilityId` query, or `/results/{facilityId}/…`; `NotificationPageFacility`) and of a signed-in rider's home
  facility and the facilities where they rode in the last 30 days (`RecentFacilities`). `NotificationListReader` asks the API for those facilities and fills in `facilityName`, which the bell and
  banner show before the title. Moving to a page about another facility reads the list again.
- No notification error is ever shown. Failed loads keep the last good list and retry from 5 s up to 5 min; a failed
  hide stays hidden in this tab, retries twice in the background and may reappear on a later page load.

## Where hides live

| Who and how long | Stored in |
| --- | --- |
| Signed in, for good or for a day | Notifications API (`notice_hide`) |
| Anyone, until the browser closes; every anonymous hide | `vt_hidden_session` session cookie |

The cookie is `HttpOnly`, `Secure`, `SameSite=Lax` and holds only notice ids, the option and when it was hidden
(`HiddenNoticeCookies`). The BFF prunes it to active notices whenever it serves the list. It ends
with the browser session, so it needs no consent; anonymous readers therefore see "Hide until I close the browser"
instead of "Don't show again". No browser storage is used.

## Loading and refresh

- `NotificationsLoader` (in `MainLayout`) loads the list during prerender, with a 2 s budget so a slow API never
  holds up the page, and hands it to the interactive runtime through `PersistentComponentState`. Notices are in the
  first paint, for anonymous visitors too.
- `NotificationsState` (scoped per tab or circuit) holds the list, computes what is visible from the dates using the
  server's clock, and raises one `Changed` event. Once interactive it wakes at the next start, end or hide expiry,
  polls every 2 minutes, and refreshes when the tab becomes visible (`wwwroot/visibility.js`). An admin's save
  refreshes their own tab.
- There is no push: no SignalR hub, Redis fan-out or Service Bus consumer.

## Render modes

- **WebAssembly**: `NotificationsHttpService` calls the BFF on the shared `HttpClient` (`BffAntiforgeryHandler`),
  sending `If-None-Match` so unchanged polls return 304.
- **Server (prerender and circuits)**: `ServerNotificationsService` reads through the Notifications client directly.
  During prerender it merges the hide cookies; a circuit cannot see or set cookies, so it keeps the hides it already
  knows and sends hides through the browser to the BFF with the page's antiforgery token.

## BFF routes

| Route | Behaviour |
| --- | --- |
| `GET /api/notifications/active` | The caller's list with cookie hides merged in. Signed-in callers use their token; anonymous callers, an expired sign-in and a token the API rejects all get the anonymous list. `ETag` and 304. |
| `PUT /api/notifications/{id}/hide` | `{ "for": "good" \| "day" \| "session" }`. Signed in and good or day: the API. Otherwise a cookie. Antiforgery required. |
| `DELETE /api/notifications/{id}/hide` | Removes the cookie entry and, when signed in, the API hide. |
| `/api/admin/notifications/*` | Proxied to the API for `Notifications.Admin`; validation problems keep their field errors. |
