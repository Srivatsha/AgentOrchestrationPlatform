---
name: build-platform-api-consolidation
description: Tier 10 — three executables, one per trust zone (Platform API, Agent Runner Worker, Credential Broker), with user and service callers told apart by principal type and segregated by database permission sets.
---

# Build: Platform API Consolidation

## Tier & dependencies
- Tier: 10
- Depends on: `build-permission-enforcement`, `build-admin-users` (project membership changes the same routes), `build-agent-tool-calling` (touches the Runner), `build-run-operations`, `build-approvals-hitl`, `build-workflow-registry`, `build-web-api-gateway`
- Blocks: `build-opentelemetry` (instrument the final set of hosts)
- Changes authentication and the network design: Architect on Opus; `security-agent` mandatory, with re-review of every blocking fix. `devops-agent` for deployment files.

## Source of truth: owner decisions, 2026-11-12
- **Real consolidation (option A).** Three executables, one per trust zone:
  1. **Platform API** (web zone): Web API Gateway, Workflow Registry API and Approvals API in one host, with the trigger scheduler (today's Registry Worker) and SLA escalations (today's Approvals Worker) as background services.
  2. **Agent Runner Worker** (execution zone): unchanged role.
  3. **Credential Broker** (isolated): unchanged.
- **Callers are told apart by who they are, and segregated by permission sets**: "Security review should be able to distinguish between the caller and users, and segregate them based on the permission sets."
- Spec §20 already plans this split: OIDC Authorization Code with PKCE for people, client credentials for services.

## Current state (coordinator, master `7b4754c`, 2026-11-13)
- Both blocking chunks are merged: agent tool calling (`a1894c8`, migration 0038) and admin users (`55284b5`, migration 0039). Last migration 0039.
- Project membership: `IProjectAccessPolicy` (ProjectsService) is used by the Gateway (`CallerProjectAccess`, `IProjectScopeReader`), the Registry (`ProjectAccessFilter` endpoint filter) and the Approvals API (`IApprovalProjectAccess`). After the merge these become one host: keep exactly one policy registration and keep the Registry filter on every workflow- and version-addressed route.
- Current hosts and ports: Web API Gateway :5000, Workflow Registry API :5130, Workflow Registry Worker, Approvals API :5299, Approvals Worker (not started by dev-services-up), Agent Runner Worker, Credential Broker :8443.
- Service callers today: the Runner calls the Approvals API with a symmetric service token (`ServiceAuth:*`); the Registry Worker signs a Gateway user-style token with the shared `Jwt` key to start trigger runs (`POST /api/v1/runs`). Both move to the principal-kind design below.
- The Approvals API suite once took 49 minutes in a chunk run (probably email retry delays); check notification retry settings in tests so the merged host's suites stay fast.
- Nothing else runs in parallel with this chunk: it changes every host, so other chunks wait.

## Diagram
`docs/architecture/swyft-architecture.drawio` (open in draw.io or the VS Code Draw.io extension): page 1 is the target architecture, page 2 the Platform API internals, page 3 today versus target. Keep it current as part of this chunk.

## Design (required; the Architect may refine and records any change in the ledger)
- **Two principal kinds.** Every request resolves to exactly one of:
  - a **user principal**: a user token (dev issuer today, Keycloak later), resolved to a tenant user whose personas decide permissions (unchanged);
  - a **service principal**: a service token (separate issuer, audience and key; client credentials when Keycloak lands), resolved to a registered service account whose **service permission set** decides permissions.
- **Service permission sets live in the database,** like personas, because personas are the only authorization authority (§18). New tables (next free migration) for service accounts and their permission codes, seeded with the least each caller needs. For example:
  - `agent-runner`: create approval tasks, cancel tasks for a run, raise run events;
  - `trigger-scheduler`: start a run for a trigger's own workflow only.

  Service accounts never hold user personas, and users never hold service permissions.
- **Policies name the principal kind as well as the permission.** One `IPermissionChecker` answers for both kinds. Person-facing routes refuse service principals and service routes refuse user principals, as the Approvals API does today, but enforced in one place. Service routes sit under one distinct path prefix (for example `/internal/v1/...`) so the network policy can restrict them to the execution zone.
- **Asymmetric service tokens.** The Runner signs service tokens with a private key that only it holds; the Platform API holds only the public key, so it can validate but never mint them. This keeps today's rule ("the service-token key is never deployed to the Gateway") true after the merge. The in-process trigger scheduler calls the run-start service directly (no self-signed HTTP token).
- **Background services:** a SQL lease (`sp_getapplock` or a lease row) so exactly one Platform API instance runs the trigger scheduler and SLA escalations at a time.
- **Code boundaries stay:** each component keeps its own Domain, Application and Infrastructure projects and its own `Add<Component>` DI extension. The Platform API host only composes them. No component reaches into another's database tables.
- **Approvals' SQL write path** (raising `ApprovalResolved` on the task hub) keeps its limited permission; record how the merged host's login is limited.

## Deliverables
- [ ] `AgentPlatform.PlatformApi` host composing the Gateway, Registry and Approvals components, plus the two background services. The old `WebApiGateway.Api`, `WorkflowRegistry.Api`, `WorkflowRegistry.Worker`, `ApprovalsHitl.Api` and `ApprovalsHitl.Worker` hosts are removed, or reduced to thin compatibility shims for one release if the Architect judges that safer (record which).
- [ ] Principal kinds, service accounts and service permission sets as designed; every existing route assigned a principal kind and a permission; the route-enumeration test fails on any route without both.
- [ ] Runner switched to asymmetric service tokens and the new internal routes; the Gateway-to-Approvals and Gateway-to-Registry HTTP hops become in-process calls behind the existing interfaces.
- [ ] One API port (5000); the Console calls only it. Registry and Approvals URLs disappear from configuration.
- [ ] `scripts/dev-services-up.ps1` and `.sh` start three .NET processes and the Console; the Approvals SLA escalations now run in dev too.
- [ ] Deployment files: docker-compose, `infra/k8s`, Terraform network policy, and `docs/network-isolation-design.md` rewritten for three trust zones, including the internal-route ingress rule.
- [ ] Docs: `CLAUDE.md` (layout, ports, shared resources), `docs/local-development.md`, `docs/platform-status.md`.

## Definition of done
- Every route family keeps its current behaviour (existing suites pass against the new host).
- New tests:
  - a user token is refused on every service route and a service token on every person route;
  - a service account can do only what its permission set allows;
  - a forged or user-key-signed service token is refused;
  - only one instance runs the trigger scheduler under the lease;
  - triggers still start runs, approvals still pause and resume runs, and cancel still closes tasks.
- A memory comparison before and after on this machine, in the report.
- Full backend and Console suites pass. Security sign-off with re-reviews.

## Do not
- Do not merge the Agent Runner Worker or the Credential Broker into the Platform API.
- Do not give any service account a user persona, or any user a service permission.
- Do not merge component code or databases; only the hosting changes.

## Isolation
- Branch `feat/platform-api` from `master`, worktree `C:\wt\papi`, database `AgentPlatformPapi`, ports 88xx. Follow `CLAUDE.md`. Specialists in the foreground, one at a time.
- Status docs and `CLAUDE.md` changes go in the report as ready-to-paste blocks, except the deployment and network docs, which are part of the deliverable.
