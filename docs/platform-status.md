# Platform status: what is implemented

The current state of `master`, written so an agent or engineer doesn't have to rediscover it.

- **Last updated:** 2026-11-07, at `master` `8ab63b8`.
- **Target design:** `planning/component-technical-specification.md`.
- **History:** `docs/implementation-log.md`.
- **Review verdicts:** `.claude/build-status.md`.

**Keep this current.** Each chunk updates its component's section before its final review, and the Architect checks it.

## At a glance

| Area | State |
|---|---|
| Authoring (Workflow Studio) | Working: canvas, versions, AI-assisted edits, simulation, triggers, comments, templates, promotion |
| Running a workflow | Working end to end for the HTTP, decision, transform, wait, fork/join, for-each, sub-workflow and approval nodes |
| Human approvals | Working through authenticated APIs since `3dd613c`. The Console inbox UI still needs `build-approval-inbox-ui` |
| Cancel and run again | Working, in the Console's Execution > Runs and in Studio's run panel (since `8ab63b8`) |
| Run status in lists and metrics | Accurate since `4e160c6`. The Runner records status as it happens |
| Sign-in | A dev token issuer only (`DevAuthController`). Real OIDC needs `build-identity-provider` and `build-console-sign-in` |
| Authorization | Database personas in the Gateway. The Registry has no permission checks yet (`build-permission-enforcement`) |
| Agents as reusable objects | Not built (`build-agent-catalog`, `build-agent-invoke`) |
| Queue processing | Queues store items, but nothing consumes them (`build-queue-consumer`) |
| Reporting and operations views | Not built (tier 11) |

## Database
- **Shared dev database:** `.\SRI` / `AgentPlatformDev`, using Windows auth and `TrustServerCertificate=True`. It is set in each host's `appsettings.Development.json` under `ConnectionStrings`; for example, the Gateway's keys are `Gateway` and `WorkflowRegistry`. The base `appsettings.json` files deliberately have no connection string.
- **Migrations:** DbUp scripts in `src/AgentPlatform.DataModel.Migrations/Scripts/Schema`, `0001`–`0030`. Apply them with `dotnet run --project src/AgentPlatform.DataModel.Migrations -- --seed`; it is safe to re-run. Gaps in the numbering, such as 0022–0025, are expected.
- **Schemas:**
  - `ref`: codes, including run status, approval status and environments
  - `tenancy`: tenants, users, roles, permissions and role-permission mappings
  - `registry`: workflows, versions, promotions, triggers and allowed credential scopes
  - `execution`: `RunHistory`, idempotency keys and cancellation requests
  - `hitl`: approval tasks
  - `security`, `knowledge`, `connectors`, `observability` (including `CostLedger`)
  - `projects`, `queues`, `assets`
  - `studio`: chat, layouts and comments
- **Engine schema:** DTF uses schema `dt` with task hub `AgentPlatform`. Tests use private schemas so they never steal dev runs.
- **Run statuses:** eight values in `ref.RunStatusCodes`. Never add a ninth.

## Services and how they connect

| Host | Dev address | Role |
|---|---|---|
| `WebApiGateway.Api` | `http://localhost:5000` | The only API the Console calls. It handles authentication, personas and tenant scoping |
| `WorkflowRegistry.Api` | `http://localhost:5130` | Workflows, versions, promotion and triggers. Studio calls it directly |
| `WorkflowRegistry.Worker` | no port | Fires cron triggers about every 15 s |
| `AgentRunner.Worker` | no port | The DTF worker that executes runs. It serves `Dev` by default |
| `ApprovalsHitl.Api` | `http://localhost:5299` | Approval task lifecycle. The Runner creates tasks here with a service token |
| `ApprovalsHitl.Worker` | no port | Approval reminders and escalations by SLA |
| `CredentialBroker.Api` | `http://localhost:8443` | Short-lived, run-scoped credential leases. Its dev backend is in memory |
| Console (Vite) | `5173`, or the next free port | React UI. It proxies to the Gateway through `VITE_GATEWAY_URL` |

**Network rule (`docs/network-isolation-design.md`):** the Gateway never calls the Credential Broker or the Runtime. The execution plane calls out; the control plane does not call in.

**Auth:** dev JWTs are signed with the shared `Jwt:SigningKeyBase64` key. That key must match in the Gateway, the Registry API and the Registry Worker. Service-to-service calls (Runner to Approvals) use separate service tokens, which cannot resolve approval tasks.

## Components

### Workflow Registry
- **Endpoints:** `/api/v1/workflows`, covering:
  - definitions and drafts
  - versions: list, head, get, restore
  - promotions overview and `promotion-check`
  - promote and rollback
  - triggers: list, create, enable
  - webhook fire
- **Promotion rules:** environments come from `ref.EnvironmentCodes`. Whether an environment needs a separate approver is data (`RequiresSeparateApprover`); by default Dev doesn't, and Staging and Prod do. The server-side promotion gate checks the version and its declared credential scopes against `registry.AllowedCredentialScopes`.
- **Other:** workflows can be soft-deleted, and saves use optimistic concurrency.
- **Limits:**
  - no permission checks (personas) on Registry routes yet;
  - no tenant-wide "what is live where" endpoint, which `build-release-console` adds;
  - `EfWorkflowDefinitionStore.CreateAsync` does not validate the project ID.

### Agent Runner (execution)
- **What it does:** interprets the workflow graph as a DTF orchestration. Node types: `harness.turn`, `toolkit.http`, `notify.webhook`, `approval.human`, decision, transform, wait, fork/join, for-each, `workflow.call` (sub-workflow), and retry/timeout.
- **Cancel:** cooperative, through the `RunCancelRequested` event, never through terminate. It reaches child sub-workflows and branches, and the run ends `Cancelled`.
- **Status:** written as it happens (Running, Paused, Retrying, final), through activities. A terminal-status guard in SQL stops a finished status from being overwritten.
- **Limits:**
  - `ToolSchemas` is empty in `HarnessActionNodeExecutor`, so agents can't call tools (`build-agent-invoke`);
  - runs started before `3dd613c` can't cancel their sub-workflows;
  - with several approval waits open, the run shows `Running` after the first resolves.

### Approvals (HITL)
- **API:** `ApprovalsHitl.Api` requires authentication. Task creation is idempotent per node while pending, and a concurrent resolve returns "already handled".
- **Gateway:** `GET /api/v1/approvals` returns the inbox, filtered to tasks the caller may resolve. `GET /{taskId}` and `POST /{taskId}/resolve` map errors to 403, 404 and 409.
- **Outcome:** a rejection ends the run `Cancelled` (the §23 default, through `RunEndClassifier`).
- **Limits:**
  - creating a task takes 5–10 s when no mail server is reachable, close to the Runner's 15 s timeout;
  - a task left pending on a cancelled run still accepts a late resolve, but nothing executes.

### Web API Gateway
- **Runs:** `/api/v1/runs` covers start, the list (with status, workflow, project and date filters, plus `nextCursor`), get, timeline, `cancel` and `rerun`. Rerun uses the currently promoted version and is refused (409) for a deleted workflow.
- **Other controllers:** Approvals, Projects, Queues, Assets, Personas, Dashboard, ConnectorCatalog, Session, DevAuth, and Studio's chat, chat sessions, layouts and collaboration.
- **Permissions:** database personas through `IPermissionChecker`. Seeded permissions include `runs.view`, `runs.start`, `runs.cancel`, `approvals.resolve`, `queues.manage` and `assets.manage`. Personas: Admin, Author, Approver, Viewer, Project Owner.
- **Tenant guards (`5d34093`):** queue create, all asset writes and project metrics validate project IDs, returning 404 for both missing and foreign IDs. A duplicate queue name returns 409.
- **Repair tool:** `src/AgentPlatform.WebApiGateway.RunStatusRepair` fixes run rows left stale before `4e160c6`. It previews by default; `--apply --confirm-database <name>` writes, and the shared database also needs `--allow-shared-database`.
- **Limits:**
  - Gateway policies still read the JWT `role` claim in places (`build-permission-enforcement`);
  - `DashboardController` uses bare `[Authorize]` and has the metric bugs listed in the ledger (`build-platform-dashboard`, Needs Revision);
  - `EfChatSessionStore.CreateSessionAsync` does not validate the project ID.

### Projects, Queues, Assets, Identity and Access
- **Status:** built (tier 4) with services and Gateway controllers.
- **Open revision items** (`build-console-orchestrator-modules`, Needs Revision): Console bugs in Assets (delete scope, bool and integer writes), no queue add-item or re-queue UI, no project-switcher scoping, and missing tests. These are split into `build-console-module-fixes`, `build-queue-operations`, `build-project-scoping` and `build-console-module-tests`.

### Credential Broker, LLM Gateway, Harness, Toolkit, Runtime, Observability, Multi-tenancy
- **Status:** built and approved in tiers 1–2.
- **Credential Broker:** dev uses an in-memory secret backend.
- **Toolkit:** only the HTTP connector is real (`build-connector-expansion`, which needs an owner decision).
- **Runtime:** records sessions.
- **LLM Gateway:** writes `observability.CostLedger`.

### Console (frontend/console)
- **Navigation:** one definition, `NAV_GROUPS` in `frontend/console/src/components/navConfig.tsx`.
  - Overview: Dashboard (`/dashboard`)
  - Build: Workflow Studio (`/workflow-studio`); Library planned (`build-library-console`)
  - Release: planned, Environments (`build-release-console` adds one group entry)
  - Execution: Runs (`/runs`, `/runs/:runId`), Approvals (`/approvals`), Queues (`/queues`)
  - Configure: Projects (`/projects`, `/projects/:projectId?tab=workflows|assets|queues|runs`), Assets (`/assets`), Personas (`/personas`)
- **Execution, since `8ab63b8`:**
  - **Run list:** workflow name, version, project, trigger and status, with GUIDs shown as secondary. Server-side filters (status, workflow, project with an explicit "All projects", dates) are held in the URL, with "Load more" paging through `nextCursor`. A Start run dialog starts the promoted version with a JSON input.
  - **Run detail:** built on the shared timeline. It shows node steps, the failure reason, approval and timer waits, input and output, and a link to the run it repeats. Back keeps the list's filters and tab.
  - **Actions:** Cancel, with confirmation, appears only on runs that haven't ended. "Cancellation requested" is shown as a fact. Run again appears only on ended runs and says it uses the currently promoted version.
  - **Live refresh:** stops at a final state and pauses while the tab is hidden.
  - **Shared client:** Studio's run panel uses the same client (`studio/api/runsClient.ts`: `IWorkflowRunControlClient` and `IRunTimelineReadClient`) and has Cancel.
  - **Browser test:** `e2e/run-lifecycle.spec.ts` covers start, watch, cancel and run again. It runs only with `E2E_REAL_STACK=1` and `E2E_WORKFLOW_NAME` set, and the preview needs `VITE_GATEWAY_URL` at start-up.
- **Workflow Studio:**
  - canvas, palette, properties, validation and simulation;
  - AI chat;
  - versions drawer (history, diff, restore) and promotion panel;
  - run panel and triggers;
  - comments and activity;
  - templates, import and delete.
- **Limits:**
  - the approval inbox still carries dev-only text (`dev-approver`, a 503 note), which `build-approval-inbox-ui` fixes;
  - the paused-on-approval view has component tests only;
  - Studio is crowded (`build-release-console` moves versions, promotions, live config and triggers out);
  - only one dev user is seeded, so a separate-approver promotion can't be exercised locally.

## Known test state (2026-11-07)
- **Full backend suite:** 1,131 of 1,134 passed on the run-status-sync branch.
- **IdentityAccess:** 2 `PersonaSeedDataIntegrationTests` fail on any database other than `AgentPlatformDev`.
- **Timing-sensitive:** `CancelRestartReplayTests` occasionally fails.
- **Worker binaries:** set `WORKER_FORCE_BUILD` in CI so the replay harness doesn't reuse a stale Worker binary.
