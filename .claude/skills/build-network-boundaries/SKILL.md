---
name: build-network-boundaries
description: Tier 10 — egress control and network boundaries for the three trust zones: per-zone outbound allow-lists at the network layer, an egress proxy for agent tool traffic, per-tenant outbound targets, an internal listener for service routes, and isolation tests that actually run.
---

# Build: Network Boundaries and Egress

## Tier & dependencies
- Security depth: **full threat model** (network boundaries).
- Tier: 10
- **Order (owner, 2026-11-14): run last, after every other queued chunk.**
- Depends on: `build-platform-api-consolidation` (merged `185f650`: three zones, ingress policies, `/internal/v1`), `build-agent-toolkit` (outbound URL allow-list), `build-devops-infrastructure`
- Security-relevant (network boundaries and service trust): run by the **Security Architect** (Opus). Builders: **DevOps Dev** (policies, compose, cluster tests) and **Backend Dev** (app-level egress, internal listener). **Security Engineer** and **QA Engineer** review; re-review every blocking fix.

## Source of truth: owner request, 2026-11-14
"How about egress and network boundaries": outbound traffic must be controlled as deliberately as inbound. Network boundaries are owned by the Security Architect (threat model) and implemented by DevOps Dev.

## Current state (master `54d40ae`)
- **Ingress only.** `infra/terraform/network-policy.tf` and `infra/k8s/base/{webtier,execution}` define default-deny **ingress** and allow rules (Broker reachable only from labelled execution pods on 8443; Platform API on 5000 only from the router namespace and the execution zone; public Ingress routes only `/api/v1` and `/health`). There is **no egress policy for any zone**: any pod can open a connection anywhere.
- **App-level first layer exists (Runner tools):** `AgentToolkit.Infrastructure/Security/OutboundUrlAllowlistPolicy.cs` with `PrivateNetworkClassifier` — deny-by-default host allow-list (`AgentToolkit:AllowedHosts`, one global list in the Runner's appsettings, empty by default), http/https only, every DNS answer must be public, checked pre-flight and again at connect time. Used by `HttpApiConnector` and `NotificationWebhookNodeExecutor`. Not per tenant; not applied to LLM provider calls.
- **LLM provider calls** leave from the Runner (agent and harness steps) and the Platform API (Studio chat) through the LLM Gateway, to provider hosts from routing config. No outbound restriction.
- `/internal/v1` shares port 5000 with user routes; isolation relies on the ingress allow-list and Terraform policy.
- `docs/network-isolation-design.md` "Verified vs. deferred": no policy has been proven to block anything; the three test scripts in `infra/network-policy-test/` are written but never run; `infra/k8s/overlays` missing; Terraform never validated (not installed).
- Docker Desktop 27.2 is installed on the dev machine (daemon may need starting); no Kubernetes cluster.

## Deliverables
1. **Threat model** (Security Architect, before building): zones, every legitimate outbound flow per zone (destination, port, protocol, why), data that must never leave a zone, and failure modes (DNS rebinding, redirects, proxy bypass, IPv6, metadata endpoints such as 169.254.169.254, exfiltration through LLM prompts or tool arguments). Add it to `docs/network-isolation-design.md`.
2. **Network-layer egress, default deny per zone** (Kubernetes NetworkPolicy `Egress` in `infra/k8s/base` and Terraform), allowing only:
   - Platform API: SQL Server, DNS, the identity provider, the notification transport, and the LLM egress path (Studio chat).
   - Agent Runner: SQL Server, DNS, Platform API internal service, Credential Broker 8443, and the egress proxy (all external traffic: LLM providers and tool targets).
   - Credential Broker: SQL Server, DNS, Vault.
   - Never: cloud metadata endpoints, other namespaces, the Broker from the web zone.
3. **Egress proxy for external traffic** from the Runner and the Platform API's LLM calls (a forward proxy with a host allow-list, for example Squid or Envoy, in compose and k8s). Applications send external HTTP through it via configuration; direct external egress is blocked by policy, so a bypass fails closed. The proxy logs host and decision only, never URLs with query strings or bodies.
4. **Per-tenant outbound targets (app layer):** move tool and webhook allowed hosts from the global `AgentToolkit:AllowedHosts` to tenant-scoped data (new table, next free migration), managed by tenant Admins in the Console (Configure), audited. The global list becomes a platform-wide ceiling (a tenant can't allow what the platform denies). LLM provider hosts come from routing config and must also pass the ceiling. Keep the private-network and connect-time checks.
5. **Internal listener:** serve `/internal/v1` on its own Kestrel port (for example 5001) in the Platform API, refuse it on 5000, and allow that port only from the execution zone in NetworkPolicy. Exclude `/internal/v1` from the browser CORS policy.
6. **Overlays and validation:** write `infra/k8s/overlays/{dev,staging,prod}` (resolving the `REPLACE_ENV` placeholder); run `kubectl kustomize` and, if available, `terraform fmt`/`validate`.
7. **Prove it blocks:** run `test-compose-isolation.sh` against real images with Docker. Run the two cluster scripts in a local `kind` cluster with a NetworkPolicy-enforcing CNI (for example Calico). Add egress assertions: the Runner can't reach an arbitrary external host directly; the proxy refuses a non-allowed host; no zone reaches the metadata address; the Platform API can't reach the Broker. If Docker or kind can't run, say so — don't claim it.
8. Help page for outbound targets; `docs/local-development.md` for the proxy and the kind test.

## Definition of done
- Threat model reviewed by Security Engineer; every legitimate flow in it is allowed and tested; everything else is denied and a test shows it.
- Real-database tests for per-tenant targets (tenant isolation, ceiling enforcement, audit, permission).
- Isolation scripts run with recorded output (compose and kind), or a clear statement of what couldn't run and why.
- Full backend and Console suites pass. Security Architect sign-off.

## Do not
- Do not weaken the existing private-network and connect-time checks.
- Do not log full URLs, query strings or request bodies at the proxy.
- Do not open a direct internet path for any zone "temporarily".

## Isolation
- Branch `feat/network-boundaries` from `master`, worktree `C:\wt\net`, database `AgentPlatformNet`, ports 85xx (plus the internal port's test value). Follow `CLAUDE.md`. Specialists in the foreground, one at a time.
- Status docs not edited on the branch; ready-to-paste blocks in the report.
