# Platform status: what is implemented

The current state of `master`, written so an agent or engineer doesn't have to rediscover it.

- **Last updated:** 2026-11-07, at `master` `63b398a`.
- **Target design:** `planning/component-technical-specification.md`.
- **History:** `docs/implementation-log.md`.
- **Review verdicts:** `.claude/build-status.md`.

**Keep this current.** Each chunk updates its component's section before its final review, and the Architect checks it.

## At a glance

| Area | State |
|---|---|
| Authoring (Workflow Studio) | Working: canvas, AI-assisted edits, simulation, comments, templates, Test run |
| Release (versions, promotion, live config, triggers) | Working in Release > Environments since `b12d733` |
| Running a workflow | Working end to end for the HTTP, decision, transform, wait, fork/join, for-each, sub-workflow and approval nodes |
| Human approvals | Working end to end: authenticated APIs since `3dd613c`, plus the Console inbox (pending with decision context, resolved history) since `b77aee6` |
| Cancel and run again | Working in the Console's Execution > Runs (since `8ab63b8`) |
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
  - `GET /api/v1/workflows/release-overview?projectId=&pageSize=&cursor=` (since `b12d733`): per workflow in the caller's tenant, the latest draft and the live version in each environment (version, promoted at, promoted by), plus `draftAheadOfLive`. Environments are read from `ref.EnvironmentCodes` and returned in the response. Paged: default 25, 1–100, an opaque `nextCursor`, and 400 for a bad cursor. Soft-deleted workflows are excluded. Tenant-scoped through the EF filter; no persona check.
- **Promotion rules:** environments come from `ref.EnvironmentCodes`. Whether an environment needs a separate approver is data (`RequiresSeparateApprover`); by default Dev doesn't, and Staging and Prod do. The server-side promotion gate checks the version and its declared credential scopes against `registry.AllowedCredentialScopes`.
- **Other:** workflows can be soft-deleted, and saves use optimistic concurrency.
- **Limits:**
  - no permission checks (personas) on Registry routes yet, including the overview;
  - `ref.EnvironmentCodes` has no sort column, so the overview orders environments Dev, Staging, Prod, then others alphabetically;
  - no persisted pending-promotion request (`build-promotion-review`);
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
- **Gateway:** `GET /api/v1/approvals?state=pending|resolved&limit=` returns the inbox, filtered to tasks the caller may see. Rows carry the node name, the real assignee, and the workflow name and version; closed tasks add the resolver, decision, comment and time. `GET /{taskId}` adds the run input and the preceding node's output, shortened to 8,000 characters with a `truncated` flag. `POST /{taskId}/resolve` maps errors to 403, 404 and 409. The policy is `CanResolveApproval` (Approver or Admin).
- **Outcome:** a rejection ends the run `Cancelled` (the §23 default, through `RunEndClassifier`).
- **Limits:**
  - creating a task takes 5–10 s when no mail server is reachable, close to the Runner's 15 s timeout;
  - a task left pending on a cancelled run still accepts a late resolve, but nothing executes;
  - the Gateway applies no redaction to the run input or preceding output it returns (planned for `build-permission-enforcement`).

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
  - Release: Environments (`/release/environments`, `/release/workflows/:workflowId?tab=live|versions|promotions|triggers`)
  - Execution: Runs (`/runs`, `/runs/:runId`), Approvals (`/approvals`), Queues (`/queues`)
  - Configure: Projects (`/projects`, `/projects/:projectId?tab=workflows|assets|queues|runs`), Assets (`/assets`), Personas (`/personas`)
- **Execution, since `8ab63b8`:**
  - **Run list:** workflow name, version, project, trigger and status, with GUIDs shown as secondary. Server-side filters (status, workflow, project with an explicit "All projects", dates) are held in the URL, with "Load more" paging through `nextCursor`. A Start run dialog starts the promoted version with a JSON input.
  - **Run detail:** built on the shared timeline. It shows node steps, the failure reason, approval and timer waits, input and output, and a link to the run it repeats. Back keeps the list's filters and tab.
  - **Actions:** Cancel, with confirmation, appears only on runs that haven't ended. "Cancellation requested" is shown as a fact. Run again appears only on ended runs and says it uses the currently promoted version.
  - **Live refresh:** stops at a final state and pauses while the tab is hidden.
  - **Shared client:** Studio's run panel uses the same client (`studio/api/runsClient.ts`: `IWorkflowRunControlClient` and `IRunTimelineReadClient`) and has Cancel.
  - **Browser test:** `e2e/run-lifecycle.spec.ts` covers start, watch, cancel and run again. It runs only with `E2E_REAL_STACK=1` and `E2E_WORKFLOW_NAME` set, and the preview needs `VITE_GATEWAY_URL` at start-up.
- **Approvals, since `b77aee6`:**
  - **Inbox (`/approvals`):** Pending and Resolved tabs, held in `?view=`. Pending rows show the step, workflow and version, a run link, the real assignee and the SLA, with overdue flagged. Resolved rows show the decision, resolver, comment and time.
  - **Review dialog:** shows the run input and preceding output as the Gateway returns them, with a notice when they were shortened. A rejection needs a comment and says it ends the run `Cancelled`.
  - **Errors:** 403, 404 and 409 each get their own clear message.
  - **Idempotency:** the resolve key is the task plus the page load, so a double-click collides while a second tab or person gets 409. Spec §1 still says task ID alone.
  - **Role-aware:** `NavItemDef.roles` hides Approvals for roles other than Approver and Admin. This is UX only; the server decides.
  - **Run detail:** a paused run's banner names the real assignee and step.
  - **Browser tests:** `e2e/approval-inbox.spec.ts` and `e2e/double-resolve-race.spec.ts`. They run only with `E2E_REAL_STACK=1`, `E2E_APPROVAL_WORKFLOW_NAME` (a promoted workflow with an `approval.human` node assigned to `role:Approver`) and `E2E_APPROVER_USER_ID` (a second Approver user).
- **Release, since `b12d733`:**
  - **Environments list:** one row per workflow, with a column per environment from the Registry overview, "Load more" paging, and a project filter with an explicit "All projects". "Newer draft" means the latest draft is not live there; it is not a pending approval.
  - **Workflow release page:** tabs held in the URL. Live config shows the read-only promoted graph and JSON per environment. Versions has history, compare and restore. Promotions has promote, roll back, the promotion check and who promoted what. Triggers has schedules and webhooks. Links go to Runs and to the draft in Studio.
  - **Who can promote:** decided in one place (`useCanPromote`): any signed-in role except Viewer. The server's maker-checker and separate-approver rules still apply.
  - **Moved panels:** `VersionHistoryPanel`, `PromotionPanel`, `GraphDiffView`, `ReadOnlyGraphView` and `TriggersPanel` live in `src/release/components`, one copy each.
  - **Browser test:** `e2e/release-console.spec.ts`, with `E2E_REAL_STACK=1`, `E2E_WORKFLOW_ID` and `E2E_WORKFLOW_NAME`. The preview origin must be allowed through `Cors:AdditionalOrigins`.
  - **Gitignore:** `.gitignore` ignores `[Rr]elease/` build folders, with a negation for `src/release`. Check that new files there are tracked.
- **Workflow Studio:**
  - **Toolbar:** Undo, Redo, Connect, Layout, Test run, Promote…, Save version and More. More holds View config, "Restore a recent version…", templates, comments, activity and the sample loader.
  - **Test run** (since `a3958b3`) opens a dialog that reads which version is promoted to Dev. If nothing is promoted, it offers the release page's Promotions tab. If the canvas differs from the promoted version, it warns and offers "Promote…" or "Run the promoted version anyway". The JSON input is checked before sending and remembered per workflow for the browser tab's session; Enter on Run reuses it, and the run opens in Runs. Test run never runs the canvas draft.
  - **Promote…** opens `/release/workflows/:id?tab=promotions`. **Save version** is disabled while the draft loads.
  - Canvas, palette, properties, validation, simulation, AI chat, comments, templates, import and delete.
- **Limits:**
  - the Test run unsaved-edits check compares graph JSON, so edits that only move nodes are not flagged; Test run always targets Dev;
  - one Console unit test fails intermittently under load (seen twice, not yet identified);
  - only one dev user is seeded, so a separate-approver promotion can't be exercised locally.

## Known test state (2026-11-07)
- **Full backend suite:** 1,131 of 1,134 passed on the run-status-sync branch.
- **IdentityAccess:** 2 `PersonaSeedDataIntegrationTests` fail on any database other than `AgentPlatformDev`.
- **Timing-sensitive:** `CancelRestartReplayTests` occasionally fails.
- **Worker binaries:** set `WORKER_FORCE_BUILD` in CI so the replay harness doesn't reuse a stale Worker binary.
