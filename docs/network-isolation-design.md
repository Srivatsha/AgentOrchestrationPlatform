# Credential Broker network isolation: design

This is the platform's stated top blast-radius control (blueprint: "Runtime
logs into real servers with vaulted accounts" is the single biggest
compliance risk; the Credential Broker is what stands between that and a
standing, over-privileged credential) and this chunk's one non-negotiable
per `devops-agent.md`: **the Credential Broker must be reachable only from
the execution-plane segment, never from the same ingress as the public-facing
Web API.** This document is the design and reasoning; the enforceable
artifact is `infra/terraform/network-policy.tf` (Kubernetes/OCP
`NetworkPolicy` resources) plus the namespace/label scaffolding in
`infra/terraform/namespaces.tf` and `infra/k8s/base/{webtier,execution}/`.

## What this control is, and isn't

This is a **network-layer** control. It is deliberately not the only control:
`build-credential-broker/SKILL.md`'s own Definition of Done requires "Policy
evaluation runs even for callers on the trusted internal network — no
network-location shortcut exists in the code path." That is a code-level
control belonging to that chunk, not this one. The two are complementary,
defense-in-depth layers (per `security-agent.md`'s framing): even a caller
that somehow reaches the Broker's port from the right network segment still
has to pass `IPolicyEvaluator.EvaluateAsync`'s real checks. This document and
`network-policy.tf` are only responsible for the first layer - making sure
nothing outside the execution plane can open a connection to the Broker's
port at all.

## Segment model

Two namespaces per environment (`infra/terraform/namespaces.tf`):

| Namespace | Label (`segment`) | Contains |
|---|---|---|
| `agentplatform-<env>-webtier` | `web-tier` | The .NET Web API Gateway - the only component with public ingress |
| `agentplatform-<env>-execution` | `execution-plane` | Credential Broker, Agent Runtime, Agent Runner/Executor, the local Vault dev server |

Every pod that legitimately belongs to the execution plane also carries a
pod label `network-segment: execution-plane` (see
`infra/k8s/base/execution/runner-deployment.yaml` for the Runner's copy of
this label - the Credential Broker's own future deployment manifest, built
by `build-credential-broker`, needs the same label to be reachable at all
under the policy below).

Why two labels (a namespace label and a pod label) instead of one: a
namespace label alone would let anyone who can create a pod in the execution
namespace reach the Broker regardless of what that pod actually is; a pod
label alone would let a mislabeled pod anywhere in the cluster claim
`network-segment: execution-plane` and reach the Broker cross-namespace. Both
must hold together (see the next section) - a workload has to actually live
in the execution-plane namespace *and* be the kind of thing that's allowed
to talk to other execution-plane workloads.

## The policy, and why it composes to the guarantee

Three `kubernetes_network_policy_v1` resources, all scoped to the
execution-plane namespace only (`network-policy.tf`):

1. **`execution_plane_default_deny`** - selects every pod in the namespace,
   permits no ingress at all. Without this, Kubernetes' default is
   "allow everything," and every rule below would be one allow-list entry
   in an otherwise-open namespace instead of the only way in.
2. **`execution_plane_allow_same_segment`** - selects every pod in the
   namespace, allows ingress only from a source that matches **both** a
   `namespaceSelector` (`segment: execution-plane`) **and** a `podSelector`
   (`network-segment: execution-plane`) in the same `from` entry. Kubernetes
   ANDs a namespaceSelector and podSelector listed together in one `from`
   item (this is not OR'd, and getting this backwards is the single most
   common way to write a NetworkPolicy that looks restrictive but isn't) -
   so this rule really does require both conditions, not either one.
3. **`credential_broker_isolation`** - the same `from` shape as #2, but
   scoped to pods labeled `app: credential-broker` and to
   `var.credential_broker_port` specifically, as defense in depth on top of
   #2 (least privilege: even other execution-plane workloads only reach the
   Broker's actual API port, not every port the container happens to expose).

Walking through the three scenarios this is meant to resolve:

- **A Web API Gateway pod tries to reach the Credential Broker.** It lives in
  the `web-tier`-labeled namespace, not `execution-plane`. Rule #2/#3's
  `namespaceSelector` never matches, so the connection is refused by the
  default-deny baseline. This holds regardless of what pod labels the Web
  API happens to carry - namespace segmentation is the hard boundary here,
  not a label someone could apply to the wrong pod by mistake.
- **A pod is deployed into the execution-plane namespace but forgets the
  `network-segment: execution-plane` pod label** (e.g., a debugging/utility
  pod someone drops in ad hoc). It satisfies the namespaceSelector but not
  the podSelector in rules #2/#3, so it's still denied. This is what makes
  the control resilient to "someone reused the namespace for something
  unrelated" rather than only to "someone tried to reach it from outside."
- **The real Agent Runtime/Runner reach the Credential Broker.** Both live in
  the execution-plane namespace with the `network-segment: execution-plane`
  label, matching rule #2 for general execution-plane traffic and rule #3's
  narrower port-scoped allow for the Broker specifically. Traffic succeeds.

## Why the Web API never needs a path to the Broker or the Runner

Per `build-web-api-gateway/SKILL.md`'s recorded chat decision, `StartRunAsync`
dispatches by calling the Durable Task Framework client directly against the
shared SQL Server task hub - not by making a synchronous HTTP call into the
Runner/Runtime. That means the Web API Gateway has no legitimate reason to
open a network connection to the Credential Broker, the Agent Runtime or the
Agent Runner, for anything. This policy doesn't carve out an exception for
"but the Web API needs to reach X" for any of those: if a future chunk
introduces one, that's a deliberate, reviewable addition to
`network-policy.tf`, not a gap being quietly worked around.

Run operations (component-technical-specification.md section 22) did add one
narrow, different path: the Gateway now calls the **Approvals API** over HTTP.
That is described in the next section, because it is a new path into a
component the earlier text did not cover, and it must not be mistaken for a
loosening of the Broker isolation.

## Run operations: the Approvals API paths

The Approvals API (`AgentPlatform.ApprovalsHitl.Api`) is its own deployable. It
has no connection to the Credential Broker and none must be added. Three
network facts follow from section 22 and need explicit rules (none of them is in
`network-policy.tf` yet - there is no Approvals manifest under `infra/k8s/base`
today; this section is the requirement the manifest and policy must meet when it
is written):

1. **Gateway to Approvals API (HTTP, new).** The Gateway lists, reads and
   resolves approval tasks by calling the Approvals API and forwarding the
   caller's own bearer token (the *user* scheme: the Gateway's user-token issuer
   and key). The Approvals API re-validates that token itself and takes the
   resolver identity and tenant from its claims; the Gateway is not trusted to
   say who is resolving. Needed rule: ingress to pods labeled
   `app: approvals-api` from the `web-tier` namespace, on the Approvals API port
   only. Nothing else in the execution-plane namespace becomes reachable from
   `web-tier`, and `credential_broker_isolation` is untouched, so the Gateway
   still has no path to the Broker.
2. **Runner to Approvals API (HTTP, new).** The Runner creates an approval task
   when a workflow reaches an approval node and, when a run is cancelled, calls
   `POST /api/v1/approval-tasks/cancel-for-run` to close that run's pending tasks.
   It authenticates with a *service* token: a separate signing key, audience and
   issuer from the user tokens (the Approvals API refuses to start if any two of
   them are equal), scoped to one tenant, expiring in at most five minutes, and
   accepted only by the service routes; a user token is refused there and a
   service token is refused on the person-facing routes. Needed rule: ingress to
   `app: approvals-api` from execution-plane pods labeled
   `network-segment: execution-plane`, on the Approvals API port only - the same
   AND-ed namespace and pod selector shape as rule #2. The service-token key is
   deployed to the Runner and the Approvals API only, never to the Gateway.
3. **Approvals API to the Durable Task task hub (SQL, write).** When a person
   resolves a task the Approvals API raises an `ApprovalResolved` external event
   on the run's orchestration instance, so it writes to the shared task hub
   (the `dt` schema on the SQL Server). This is a write path into the
   orchestration engine's own store from a component that is reachable from the
   web tier, so it is limited rather than assumed: the SQL login the Approvals
   API uses should be able to raise events on existing instances and nothing
   else in the task hub (it must not be able to create or terminate instances or
   read other instances' payloads), plus its own `hitl` tables and the
   tenancy and execution reads its tenant checks need. Egress from the
   Approvals API pods is likewise only SQL Server and the notification
   transport (SMTP), not the Runner, the Runtime or the Broker.

What none of this changes: the Credential Broker is still reachable only from
execution-plane pods labeled `network-segment: execution-plane`, policy
evaluation in the Broker still runs for every caller, and cancelling a run does
not call the Broker at all - each node closes its own session (revoking its
lease) before its activity returns, and cancellation is only honoured between
activities. If the Approvals API pods are placed in the execution-plane
namespace, they must not carry the `app: credential-broker` label and the new
allow-rule for the web tier must select `app: approvals-api` only; the
default-deny baseline (#1) keeps every other pod there closed to `web-tier`.

Because the Approvals API is reachable from the web tier, network location is
not what protects it. Each route authorizes the token (user or service scheme),
the tenant comes from the validated claims, and a task the caller may not see is
reported as not found. The network rules above are the first layer; those checks
are the second.

## Verified vs. deferred

**Verified in this environment:** the HCL is syntactically valid Terraform
(`terraform init -backend=false` resolved and downloaded the `kubernetes`/
`azurerm`/`random` providers against all `.tf` files in the module, which
requires parsing every file correctly - see this chunk's completion report
for why a full `terraform validate`/`plan` couldn't also run here). The
policy logic above was reasoned through by hand against the documented
Kubernetes NetworkPolicy semantics (ANDed `namespaceSelector`+`podSelector`,
default-deny-once-selected), not executed against a real cluster.

**Deferred, honestly, because no OCP cluster is reachable from this
environment and `build-credential-broker` doesn't exist yet to have a real
pod to test against:** the actual connectivity test this chunk's Definition
of Done calls for - proving the policy fails a connection from the wrong
segment, not just describing it. The test plan below is what should run the
first time this policy, a real Credential Broker deployment, and a real OCP
cluster all exist together.

## Connectivity test plan (to run once real infra exists)

A minimal script for this is checked in at
`infra/network-policy-test/test-credential-broker-isolation.sh` - it is
**written, not executed**; running it requires `oc`/`kubectl` authenticated
against a real cluster with this policy and a `credential-broker` service
already applied. It does, in order:

1. Deploy a short-lived probe pod in the `web-tier` namespace and attempt
   `curl --max-time 5` against `credential-broker.<execution-namespace>.svc:<port>`
   - **expected: connection refused/timeout** (proves the isolation).
2. Deploy a short-lived probe pod in the `execution-plane` namespace, labeled
   `network-segment: execution-plane`, and run the same `curl` -
   **expected: a response** (proves the policy isn't so strict it breaks the
   legitimate path).
3. Deploy a third probe pod in the `execution-plane` namespace *without* the
   `network-segment` label and repeat the `curl` - **expected: refused**
   (proves the podSelector half of the AND is actually enforced, not just the
   namespace half).
4. Clean up all three probe pods regardless of outcome.

A passing run is exit code 0 from the script with all three assertions
logged; the script exits non-zero and names which assertion failed
otherwise. This is the artifact whoever first has a real cluster to test
against should run before trusting this policy in Staging/Prod.
