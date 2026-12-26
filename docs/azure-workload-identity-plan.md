# Azure access without stored secrets (Keycloak-brokered identity)

Status: prototype on development, Statistics processor → Service Bus only (2026-12-13).

## Why not Azure Workload Identity

Azure Workload Identity needs Entra ID to read the cluster's service account issuer discovery document at the URL in
the token's `iss`. UpCloud UKS issues tokens as `https://kubernetes.default.svc.cluster.local` (checked with
`kubectl get --raw /.well-known/openid-configuration` on development) and does not let us set
`--service-account-issuer`, so Entra can never read it. Azure Arc workload identity needs the same API server flag.
The UKS console's *Cluster authentication → Add issuer* setting is the other direction (kubectl users signing in
through an outside IdP) and does not help.

## How it works

Keycloak runs in the cluster and has a public issuer (`https://auth.<env>/realms/velotime`), so it brokers:

1. The pod gets a projected service account token with audience = the realm issuer
   (chart `azureIdentity`, mounted at `/var/run/secrets/velotime/identity/token`, one hour).
2. The app sends it to Keycloak as a `client_credentials` client assertion
   (`urn:ietf:params:oauth:client-assertion-type:jwt-bearer`) for its own Keycloak client. That client uses the
   `federated-jwt` authenticator bound to Keycloak's Kubernetes identity provider and to the pod's ServiceAccount
   subject (`system:serviceaccount:<namespace>:<name>`). Keycloak 26.6+ supports this by default; inside the cluster
   it reads the API server's keys with its own service account token.
3. Keycloak answers with an access token whose `aud` is `api://AzureADTokenExchange` and whose `sub` is the Keycloak
   client ID (audience and hardcoded-claim mappers, no default scopes).
4. That token is the client assertion for a user-assigned managed identity whose federated credential trusts the
   realm issuer and that subject. Azure RBAC on the identity grants Service Bus data roles.

`Module.Common/Azure/AzureFederatedIdentity` does steps 2 and 4 with `ClientAssertionCredential` (it re-reads the
token file on every Entra refresh). `MessageBusConnection` uses it when `AzureIdentity:ClientId`,
`AzureIdentity:TenantId`, `AzureIdentity:KeycloakClientId`, `ConnectionStrings:keycloak` and
`MessageBus:FullyQualifiedNamespace` are all set, and falls back to `ConnectionStrings:MessageBus` otherwise.
SlimMessageBus still validates a non-empty `ConnectionString`, so identity connections pass the namespace there and
build their clients through `ClientFactory` / `AdminClientFactory`.

Pieces and owners:

| Piece | Where |
| --- | --- |
| Credential, Service Bus wiring, dead-letter monitor | VeloTimer `src/Module.Common/Azure`, every Service Bus host |
| ServiceAccount, projected token, env | VeloTimer chart `azureIdentity` (library `_azureidentity.yaml`) |
| Keycloak Kubernetes IdP and federated clients | velotime-infra `keycloak-admin-bootstrap` (`azure_federation.py`) |
| Managed identity, federated credential, Service Bus roles, client/tenant IDs in Key Vault | velotime-infra `terraform/identity` |

## Rollout on development

1. Terraform apply (development): creates the identity and writes its client and tenant IDs to Key Vault.
2. Flux applies the Keycloak reconciler, which creates the IdP and client.
3. A VeloTimer chart with `azureIdentity` reaches development; the development HelmRelease enables it for the
   Statistics processor, and the ExternalSecret adds `AzureIdentity__ClientId` / `AzureIdentity__TenantId`.
4. Check the processor consumes and publishes, then remove `ConnectionStrings__MessageBus` from its Secret.

### Every Service Bus host

Each host has its own Keycloak client and managed identity, with only the roles it uses:

| Host | ServiceAccount (chart) | Azure Service Bus role |
| --- | --- | --- |
| Statistics processor (and replay lane) | `<release>-module-statistics-processor` | Data Receiver, Data Sender |
| Timing processor (and replay lane) | `<release>-module-timing-processor` | Data Owner (the agent subscription reconciler manages subscriptions) |
| Timing API | `<release>-module-timing-api` | Data Sender, Data Receiver (reviewing [dead-lettered messages](guides/administration.md#dead-lettered-messages)) |
| Facilities API | `<release>-module-facilities-api` | Data Sender |
| Statistics API | `<release>-module-statistics-api` | Data Sender (device recording change events on `velotime-statistics`) |
| Topology job (hook) | `<release>-messagebus-topology` (`messageBusTopology.azureIdentity`) | Data Owner |

A host's identity also stands in for its `ConnectionStrings:MessageBusManagement` (Timing processor reconciler,
topology job), so the role decides what it may manage. The Timing API keeps the `agent-token-send` /
`agent-token-listen` SAS rule connection strings: it signs agents' SAS tokens with them. The topology job's
ServiceAccount is a Helm hook (weight -30) because the job runs before the release's own resources; with the identity
on, its management connection string key is optional and `AzureIdentity__ClientId` / `AzureIdentity__TenantId` come
from the same Secret unless set as values. Roll out in the same order as above: Terraform, Keycloak clients and
Secrets first, then the Helm values, then drop the SAS strings.

Keycloak refuses every bad assertion with `invalid_client`; its `CLIENT_LOGIN_ERROR` event (Keycloak log) gives the
reason (audience, subject, keys). Entra refusals show up as `AADSTS700211`/`AADSTS700213` in the processor log.

## Keycloak service clients

The same projected token replaces client secrets for calls to our own APIs. With chart `keycloakIdentity.enabled`
the pod gets `KeycloakIdentity__TokenPath`, and `Module.Common/Keycloak/ServiceAccountClientAssertion` (Duende
`IClientAssertionService`) sends the token as the `client_credentials` client assertion for every client credentials
client in the host; the client secret is then not used. The Keycloak client keeps its client ID and roles and switches
to the `federated-jwt` authenticator bound to the pod's ServiceAccount (velotime-infra: `auth.method` on the
`KeycloakOIDCClient`, issuer and subject attributes from the app-clients CronJob; verified on Keycloak 26.8.1 that the
operator's updates keep those attributes).

| Host | Keycloak client | Calls |
| --- | --- | --- |
| Statistics processor | `velotime.statistics.processor` (also its Azure identity, see below) | Timing, Facilities, Notifications APIs |
| WebUI | `velotime.webui.directory` | Keycloak admin API (user directory) |

The Timing processor's `velotime.timing.processor` made no calls and is no longer registered. Users.Migration (one-off
legacy import) keeps its secret.

"Full scope allowed" is deprecated in Keycloak 26.8. Instead of it, each client gets realm role scope mappings for the
roles its tokens need (a composite role such as `velotime-user-directory` brings its realm-management roles along);
velotime-infra's app-clients CronJob manages them.

### One client per pod

Keycloak finds a `federated-jwt` client by the assertion's issuer and subject and then refuses a `client_id` that names
another client ("client_id parameter does not match authenticated client"), so a ServiceAccount can belong to one
Keycloak client only. A pod with both identities (the Statistics processor) therefore uses its API client for both, and
the requested scope decides what the token carries (verified on Keycloak 26.8.1):

- The client's only default scope is `service_account`; `velotime` (API audience and realm roles) is optional.
- An optional per-pod client scope named after the old Azure client (`velotime.azure.statistics-processor`) holds the
  Azure audience and the hardcoded subject, so the managed identity's federated credential is unchanged.
- API calls request `velotime` (chart `keycloakIdentity.scope`, `KeycloakIdentity__Scope`); the Azure exchange requests
  the per-pod scope (chart `azureIdentity.keycloakScope`, `AzureIdentity__KeycloakScope`) with
  `azureIdentity.keycloakClientId` set to the API client.

velotime-infra's azure-federation CronJob creates the scope, sets the client's scopes and removes the old Azure client.

## Next

- Production, once development has run a while without SAS strings. Agents outside the cluster keep SAS tokens.
- Go tools (external-dns, cert-manager) read `AZURE_FEDERATED_TOKEN_FILE`; they need a sidecar that writes the
  Keycloak token there. External Secrets stays on its own credential: Keycloak's database password comes through it.
- Ask UpCloud for a public or configurable service account issuer; if that ships, native Workload Identity replaces
  the broker with the same consumers.
