# Agent registry access

Operators who run a timing agent need its container image, but should not need access to the source repository or
a GitHub personal access token. VeloTime gives each installation its own pull-only login to an agent image registry,
issued and revoked from the installation's **Agent access** tab.

Requested by the owner on 2026-12-15 ("operators get individual credentials for the registry through the agent admin
page"). The owner chose Azure Container Registry so the registry is also managed by Terraform.

## Why Azure Container Registry

| Registry | Per-operator pull-only credentials by API | What VeloTimer would hold |
| --- | --- | --- |
| GHCR | No. Packages can be shared per user, but every user pulls with a classic PAT (fine-grained PATs and GitHub App tokens cannot pull). | Nothing usable |
| UpCloud Managed Container Registry (beta) | Yes (`/1.3/container-registry/{uuid}/users`) | An UpCloud API token. Sub-account permissions have no registry target, so the token reaches the whole account. |
| Scaleway Container Registry | Only as IAM applications with API keys, scoped to a whole project | A key that can create IAM applications and policies |
| **Azure Container Registry** | **Yes: tokens on a scope map, with expiring passwords** | **Nothing new: the Timing API's existing Keycloak-brokered managed identity, given a custom role on this one registry** |

## Design

- **Registry.** One Basic-tier registry, `velotimeagents`, for all environments (owner, 2026-12-15): development runs
  the `alpha` tags, production `latest`. It holds only agent images, under `agents/`; nothing the cluster runs comes
  from it. Production's Terraform owns it (velotime-infra `terraform/agent-registry`); development finds it by name.
- **Scope map.** Terraform creates `agents-pull` with `content/read` and `metadata/read` on the agent repositories.
  Every installation login uses it.
- **Logins.** One registry token per installation, named `<prefix><installation id without dashes>`, so it survives
  agent ID edits. The prefix (`AgentRegistry:TokenPrefix`: `agent-` on production, `agent-dev-` on development) keeps
  the environments' logins apart in the shared registry. The token holds up to two passwords (`password1`, `password2`) that expire after
  `AgentRegistry:PasswordLifetimeDays` (default 365).
- **Who may manage.** `timing.manage` on the installation's facility, like enrollment codes, so facility admins can
  serve their own operators.
- **Azure permissions.** Each environment's Timing API managed identity (`timing-api` in terraform/identity) gets the
  custom role "VeloTime agent registry login manager (<environment>)" on the registry only: read the registry and scope
  maps, create, update and delete tokens, and generate token passwords. It cannot push or pull images, read any other
  Azure resource, or change the scope maps. Azure cannot limit token permissions by name, so development's Timing API
  could also manage production's logins; logins only pull agent images, so the shared registry accepts that.
- **No VeloTime storage.** Azure holds the tokens; the Timing API reads them on each request. Passwords are shown once.

## API

All under `/api/timing/admin/installations/{id}` (BFF: `/api/admin/timing/installations/{id}`), `timing.manage` on
the installation:

- `GET /registry-access`: `AgentRegistryAccessDTO`. `configured` is false when the API has no registry; otherwise the
  login server, user name, whether a login is issued, its password slots with expiry dates (never values), and the
  configured image names.
- `POST /registry-access/password`: creates the token if needed (or puts it back, enabled, on the pull-only scope map)
  and generates a password into an empty slot, else into the slot that expires first, so the newer password keeps
  working while the operator switches. Returns `AgentRegistryPasswordDTO` with the password, once.
- `DELETE /registry-access`: deletes the token; every password stops working at once.
- Deleting an installation (through either delete route) also deletes its token, even if the caller disconnects. If the
  registry cannot be reached then, the delete still succeeds and a warning names the token to delete by hand.
- Issuing, revoking and the post-delete cleanup take a PostgreSQL transaction advisory lock per installation, so two
  requests never write the same password slot and a password request racing a delete cannot leave a login behind.
- Registry calls skip the standard resilience handler (its retries would repeat password POSTs and its 30 s total
  timeout is shorter than provisioning polls): the Timing API's ARM client has a 30 s per-request timeout, and the
  WebUI BFF reaches these routes through its own Timing client with a 3 minute timeout. Timeouts answer 503.

404 for an unknown installation, 503 when no registry is configured or Azure refuses or fails the call.

## Configuration (Timing API)

| Setting | Meaning |
| --- | --- |
| `AgentRegistry:ResourceId` | ARM ID of the registry (vault `velotime-agent-registry-id`) |
| `AgentRegistry:LoginServer` | `velotimeagents.azurecr.io` (vault `velotime-agent-registry-login-server`) |
| `AgentRegistry:Repositories` | Comma-separated images shown to admins, with the tag to run, e.g. `agents/velotime-agent-x2:latest` (vault `velotime-agent-registry-repositories`) |
| `AgentRegistry:TokenPrefix` | Login name prefix, default `agent-`; 2 to 18 lowercase letters, digits and dashes ending in a dash (vault `velotime-agent-registry-token-prefix`) |
| `AgentRegistry:ScopeMap` | Scope map name, default `agents-pull` |
| `AgentRegistry:PasswordLifetimeDays` | 1 to 730, default 365 |

The feature also needs `AzureIdentity` (docs/azure-workload-identity-plan.md). Without both, the tab says no registry
is set up.

## Publishing images

The concrete agents are built outside this repository. Terraform creates a push token `ci-push` on a scope map limited
to `agents/*` and puts its password in production's vault (`velotime-agent-registry-push-password`); the agent repository stores
it as an Actions secret and pushes with `docker login velotimeagents.azurecr.io -u ci-push`: `agents/velotime-agent-x2` and `agents/velotime-agent-p3`, tagged `alpha` for development and `latest` for production. Rotate it by tainting
`azurerm_container_registry_token_password.push` and applying.

## Not done

- Revoking an agent does not revoke its registry login: a revoked agent is usually being re-installed and still needs
  the image. Revoke the login separately when the operator should lose access.
- No audit trail in VeloTime of who issued a password; Azure's activity log records the `generateCredentials` calls
  under the Timing API identity.
