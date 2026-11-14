# Trust zones and network isolation: design

Rewritten for build-platform-api-consolidation (three executables, one per trust zone). It replaces the
earlier two-segment text that described the Web API Gateway, the Workflow Registry API, the Approvals API
and their workers as separate hosts. Those hosts and the ports 5130 and 5299 no longer exist.

The platform's stated top blast-radius control is unchanged: **the Credential Broker must be reachable only
from the execution zone, never from the same ingress as the public-facing API.** What changed is the shape
around it: three zones, a distinct internal route prefix, asymmetric service tokens, a single background-service
owner, and per-service database logins.

Enforceable artifacts: `infra/terraform/network-policy.tf` and `namespaces.tf`, `infra/k8s/base/{webtier,execution}/`,
`docker-compose.yml` (the `apps` profile, local only) and the three scripts in `infra/network-policy-test/`.

## The three zones

| Zone | Executable | Port | Who may open a connection to it |
|---|---|---|---|
| Web | Platform API (`AgentPlatform.PlatformApi`): Gateway, Workflow Registry and Approvals APIs, plus the trigger scheduler and SLA escalation background services | 5000 (the only API port; the Console calls only this) | the public ingress, on an allow-list of routes; and execution-zone pods, for `/internal/v1` in practice |
| Execution | Agent Runner Worker (`AgentPlatform.AgentRunner.Worker`) | none inbound | nothing outside the execution zone; it pulls work from the Durable Task hub and calls out |
| Isolated | Credential Broker (`AgentPlatform.CredentialBroker.Api`) | 8443 | execution-zone pods labeled `network-segment: execution-plane`, on 8443 only |

Namespaces per environment: `agentplatform-<env>-webtier` (label `segment: web-tier`) and
`agentplatform-<env>-execution` (label `segment: execution-plane`). The Broker sits in the execution namespace but
has its own, narrower rule (below); its isolation is a policy, not a third namespace. Pods in the execution zone
carry `network-segment: execution-plane`. Both labels must hold together: a namespace label alone would admit any
pod dropped into the namespace, and a pod label alone would admit a mislabeled pod from anywhere.

Call directions that exist:

- Console to Platform API (public ingress, `/api/v1`).
- Runner to Platform API (`/internal/v1`, in-cluster Service `platform-api-internal`, service token).
- Runner to Credential Broker (8443).
- Platform API, Runner and Broker each to SQL Server, with separate logins.
- The Platform API never calls the Runner or the Broker. Runs are started through the Durable Task client against
  the shared task hub, and Gateway-to-Registry and Gateway-to-Approvals hops are now in-process calls, so no network
  rule for them exists any more.

## The Credential Broker rule (unchanged guarantee)

Three `kubernetes_network_policy_v1` resources in the execution namespace (`network-policy.tf`):

1. `default-deny-ingress` selects every pod and permits no ingress.
2. `allow-execution-plane-internal` allows ingress from a source that matches **both** a `namespaceSelector`
   (`segment: execution-plane`) and a `podSelector` (`network-segment: execution-plane`) in the same `from` entry.
   Kubernetes ANDs the two when they share one `from` item; listing them as two items would OR them.
3. `credential-broker-isolation` applies the same AND-ed source to pods labeled `app: credential-broker`, on
   `var.credential_broker_port` (8443) only.

Walk-through: a Platform API pod lives in the `web-tier` namespace, so the namespace selector never matches and
the default-deny refuses it, whatever labels it carries. An unlabeled debugging pod in the execution namespace
satisfies the namespace half but not the pod half and is refused. The Runner satisfies both and connects.

This is the network layer only. The Broker still evaluates policy for every caller, including callers on the
trusted network (`build-credential-broker`), and cancelling a run does not call the Broker (each node closes its
own session before its activity returns).

## The web zone and the `/internal/v1` rule

The Platform API serves two kinds of route on one port, told apart by principal kind in the host:

- person-facing routes under `/api/v1/...`: user tokens only; a service token is refused;
- service routes under `/internal/v1/...`: service tokens only; a user token is refused. Any route that declares
  neither is refused by the deny-by-default fallback policy.

**Ingress rule: `/internal/v1` is reachable from the execution zone only.** Two layers carry it:

1. `infra/k8s/base/webtier/ingress.yaml` is an allow-list. Only `/api/v1` (prefix) and `/health` (exact) are routed
   from the public ingress. `/internal/v1` is absent, so a public request to it gets a router 404. An Ingress
   cannot express "deny", so the rule is the absence of a route: **never add a catch-all `/` Prefix path** to the
   public Ingress, because it would route the internal prefix.
2. The Runner does not use the public hostname. It calls the in-cluster Service `platform-api-internal:5000`
   (`PlatformApi:BaseAddress`), which has no Ingress at all.

Network policy for the web namespace (`network-policy.tf`): `default-deny-ingress`, then `platform-api-ingress`
allowing port 5000 only from (a) the ingress controller's namespace (OpenShift label
`policy-group.network.openshift.io/ingress`) and (b) execution-zone pods (the same AND-ed shape as above). A
NetworkPolicy matches addresses and ports, not paths, so it cannot by itself keep `/internal/v1` away from the
ingress controller; that is what layer 1 is for. The host's own principal-kind check is the third layer: even if a
route leaked, a user token cannot use a service route.

The Platform API has no allow rule toward the Broker, and no Broker rule names the web namespace.

## Service tokens: asymmetric keys

- The Runner signs service tokens (RS256) with a **private key only it holds**: `ServiceAuth:PrivateKeyPath` (a
  mounted file) or `ServiceAuth:PrivateKeyPem`, with issuer `agentplatform-agent-runner`, audience
  `agentplatform-platform-api-internal` and `ServiceAuth:ClientId` = a row of `tenancy.ServiceAccounts`.
- The Platform API holds **only the public key**: `ServiceAuth:PublicKeyPath` or `PublicKeyPem`. The host refuses
  to start if anything under `ServiceAuth` looks like private or symmetric key material, so it can validate service
  tokens and can never mint one. This keeps the earlier rule "the service-token key is never deployed to the web
  tier" true after the merge.
- The user-token signing key (`Jwt:SigningKeyBase64`) is separate and is held by the Platform API only. A token
  signed with it is not a valid service token, and the reverse.
- The in-process trigger scheduler starts runs by calling the run-start service directly, so no self-signed HTTP
  token exists.
- Distribution: the private key is a Kubernetes Secret (`service-private-key`) mounted only by the Runner
  Deployment; the public key is a Secret (`service-public-key`) mounted only by the Platform API Deployment.
  Nothing is committed. Locally, `scripts/gen-dev-service-keys.sh` writes a throwaway pair to the gitignored
  `.dev-keys/`. These are platform secrets, not application secrets: they are provisioned from the platform's
  secret store, not through the Credential Broker.
- Rotation: publish the new public key to the Platform API and the new private key to the Runner together. The host
  trusts one public key, so rotation is a brief coordinated restart until multi-key trust is added.

## Background services: one owner at a time

The trigger scheduler and SLA escalations run inside the Platform API. With more than one replica (the Deployment
uses 2) a SQL lease built on `sp_getapplock` (Exclusive, session-owned, no wait; `SqlDistributedLease` in
`AgentPlatform.Coordination.Infrastructure`) makes exactly one instance run each service at a time. The others
retry on `BackgroundServices:Lease:RetryInterval` and take over when the holder's session ends. There is no extra
network consequence: both services use only SQL and in-process calls. `BackgroundServices:Enabled` switches them
off per instance.

## Database login separation

Application authorization has two sets: personas for people, and service permission sets for machines. Migration
`0040_Tenancy_ServiceAccounts.sql` creates `tenancy.ServiceAccounts`, `tenancy.ServicePermissions` (every code
prefixed `svc.`) and `tenancy.ServiceAccountPermissions`, seeded with `agent-runner` (create approval tasks, cancel
tasks for a run) and `trigger-scheduler` (start a run for a trigger's own workflow). A user can never hold a
service permission and a service account can never hold a persona, by table structure.

**Gap to record: migration 0040 creates no SQL login.** It grants nothing at the database level, and the repository
defines no logins beyond `app_role` and `app_user`. The database-side separation below is therefore a deployment
requirement that still has to be provisioned (a task for the Architect and the DBA, then scripted under `infra/`).
Until it is, a compromised host holds whatever its connection string allows.

| Login | Used by | Should be able to |
|---|---|---|
| `platform_api` | Platform API | the application schemas it owns through `app_role`; read `tenancy.ServiceAccounts` and `tenancy.ServicePermissions`; **raise events on existing Durable Task instances and nothing else in `dt`** (no creating or terminating instances, no reading other instances' payloads) |
| `agent_runner` | Agent Runner Worker | the Durable Task worker's `dt` access and its own execution tables; no write to `tenancy.*` |
| `credential_broker` | Credential Broker | its own schema only; nothing in `dt`, `hitl` or the tenancy tables |

The Platform API's `dt` write path keeps the limit the Approvals API had before the merge: it exists only so that a
person's approval can raise `ApprovalResolved` on the run. Egress from the Platform API pods should likewise be SQL
Server and the notification transport (SMTP) only, not the Runner or the Broker (not yet enforced by an egress
policy). Locally, every host uses the throwaway `sa` login and none of this is enforced.

## Pipeline secrets

Registry credentials, cloud auth and signing keys the pipeline itself needs live in the CI platform's secret store.
Application-facing secrets (connection strings, the user-token signing key, the service keys above) are created as
cluster Secrets from the platform's secret store, never in git or images. Nothing here competes with the Credential
Broker's role for application credentials the platform brokers to tools.

## Verified vs. deferred

Validated in the authoring environment (no cluster, no Terraform binary):

- `docker compose config` for the default stack and the `apps` profile.
- `kubectl kustomize` for `infra/k8s/base/webtier` and `infra/k8s/base/execution`.
- Brace balance and hand review of the added HCL. `terraform fmt` and `terraform validate` could not run
  (Terraform is not installed here), so the new `kubernetes_network_policy_v1` resources and the
  `platform_api_port` variable are unvalidated by `terraform validate` or `plan`.
- `bash -n` syntax checks of the three test scripts and the key script.

**Not validated, and not claimed:** that any policy blocks traffic. That needs a live cluster. The three scripts are
written, not executed:

1. `infra/network-policy-test/test-credential-broker-isolation.sh`: a web-tier probe, a labeled execution probe and an
   unlabeled execution probe against the Broker (denied, allowed, denied).
2. `infra/network-policy-test/test-internal-route-isolation.sh`: the public route must not serve `/internal/v1`; a
   labeled execution pod must reach it (401 unauthenticated); an unlabeled pod must be refused.
3. `infra/network-policy-test/test-compose-isolation.sh`: the local analogue (platform-api cannot reach the Broker,
   agent-runner can, no private key in the Platform API container); needs a Docker daemon and built images.

Run 1 and 2 before trusting the policies in Staging or Prod. A passing run is exit code 0 with every assertion logged.

Open items: the OpenShift ingress namespace label differs on plain Kubernetes; the Console's own hostname is outside
these manifests; per-environment overlays (`infra/k8s/overlays`) and the `REPLACE_ENV` placeholder in the Runner's
Platform API address are not yet written; the Dockerfiles for the three hosts were not built here; the `ci.yml`
image-discovery comments still name the walking skeleton; SQL login separation is unprovisioned (above).
