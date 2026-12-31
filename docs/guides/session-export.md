# Session export

Riders download a session as FIT or TCX from its page (coaches too), and can send their own sessions to Strava
([docs/session-export-plan.md](../session-export-plan.md), [api/export-contract.md](../../api/export-contract.md)).
Strava uses its own consent with `activity:write`, owned by the Export service; signing in with Strava through
Keycloak grants nothing here. Account › Security (`/me/account?tab=security`) connects and disconnects Strava, and
the session page (`/me/sessions/{id}`) sends the session and shows the upload status. Skating sessions go up as
skating activities: the FIT file carries the facility's sport, and Strava picks the activity type from it. The BFF builds the FIT file from the rider's own session and the
Export API's worker uploads it within Strava's rate limits.

The FIT file carries the temperature at the track (else the one the rider's device recorded) and the description a line with the conditions, when they are known
([api/export-contract.md](../../api/export-contract.md#conditions)). Strava works out its own weather from GPS and has no fields for the rest.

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
   topology job from [topology.json](../../src/MessageBus.Topology/topology.json). The Statistics processor publishes to it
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
