# Platform status: what is implemented

The current state of `master`, written so an agent or engineer doesn't have to rediscover it.

- **Last updated:** 2026-11-07, at `master` `95b00d7`.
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
| Sign-in | A dev token issuer only (`DevAuthController`), with sign-in by name and a header tenant switch (since `90fdff4`). Real OIDC needs `build-identity-provider` and `build-console-sign-in` |
| Authorization | Database personas decide every Gateway and Registry route through `IPermissionChecker` (since `2f15809`). Tokens carry identity only (`sub`, `tenant_id`). The Console gates on `permissionCodes` from `session/me` |
| Agents as reusable objects | Definitions and API built (since `7ffd8b7`, migration 0033). Workflows run pinned agent versions with allow-listed tool calls through the `agent.invoke` node (since `d455d78`); real-model tool calling and the Agent Hub UI are still to come |
| Queue processing | Queues store items, but nothing consumes them (`build-queue-consumer`) |
| Reporting and operations views | Not built (tier 11) |

## Database
- **Shared dev database:** `.\SRI` / `AgentPlatformDev`, using Windows auth and `TrustServerCertificate=True`. It is set in each host's `appsettings.Development.json` under `ConnectionStrings`; for example, the Gateway's keys are `Gateway` and `WorkflowRegistry`. The base `appsettings.json` files deliberately have no connection string.
- **Migrations:** DbUp scripts in `src/AgentPlatform.DataModel.Migrations/Scripts/Schema`, `0001`–`0039`. Apply them with `dotnet run --project src/AgentPlatform.DataModel.Migrations -- --seed`; it is safe to re-run. Gaps in the numbering, such as 0022–0025, are expected.
- **Schemas:**
  - `ref`: codes, including run status, approval status and environments
  - `tenancy`: tenants, users, roles, permissions and role-permission mappings
  - `registry`: workflows, versions, promotions, triggers and allowed credential scopes
  - `execution`: `RunHistory`, idempotency keys and cancellation requests
  - `hitl`: approval tasks
  - `security`, `knowledge`, `connectors`, `observability` (including `CostLedger`)
  - `projects`, `queues`, `assets`
  - `studio`: chat, layouts and comments
  - `agents`: agents, versions, tools, tool versions and agent-tool links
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
  - `GET /api/v1/workflows/release-overview?projectId=&pageSize=&cursor=` (since `b12d733`): per workflow in the caller's tenant, the latest draft and the live version in each environment (version, promoted at, promoted by), plus `draftAheadOfLive`. Environments are read from `ref.EnvironmentCodes` and returned in the response. Paged: default 25, 1–100, an opaque `nextCursor`, and 400 for a bad cursor. Soft-deleted workflows are excluded. Needs `workflows.view`.
- **Design system (since `84ac4e7`):**
  - **Tokens:** one source, `frontend/design-tokens/tokens.css`, documented in its README. Changing a token restyles every page; for example, `--color-accent` changes buttons, tabs and the header mark.
  - **Classes in `index.css`:** `btn-primary`, `btn-secondary`, `btn-ghost`, `btn-danger` (solid, for confirming a destructive action), `btn-danger-text`, the `btn-sm` and `btn-icon` sizes, `toolbar`, `toolbar-group`, `tab-list` and `tab`.
  - **Components in `src/components/ui`:** `Button`, `PageHeader`, `Toolbar` and `ToolbarGroup`, `Tabs`, `EmptyState` and `Alert`. Every page and the Studio toolbar use them, with no hand-built tab lists, toolbars or raw colours left.
  - **Danger style:** `ConfirmDialog tone="danger"` for delete, archive, cancel run, roll back, workflow delete and persona revoke. Approval Reject submits with the danger button.
  - **Header (`src/components/chrome`):** product mark, tenant, environment badge, project picker, Help and a user menu.
  - **Footer:** version and build, environment, an "All systems" placeholder and Docs.
  - **Configuration:** `VITE_ENVIRONMENT_NAME`, `VITE_APP_VERSION`, `VITE_APP_BUILD` and `VITE_DOCS_URL`.
  - **Style guide:** `/dev/ui`, dev builds only, shows every token and component in light and dark.
  - **Hidden by permission:** every Console action, through `src/auth/permissionMatrix.ts` (see Permission gating).
- **Code viewer (since `95b00d7`):**
  - **Components:** `CodeBlock` and `JsonView` in `components/ui/`. They are hand-written, with no third-party highlighter. Tokens render as React elements, so content is escaped.
  - **Colours:** syntax colours are `--color-syn-*` tokens, AA in light and dark (`frontend/console/scripts/syntax-contrast.mjs`).
  - **Features:** line numbers, copy, wrap, collapsible JSON, and "Show N more lines". Expression, JavaScript, SQL and C# load on demand. JsonView changes only whitespace and shows invalid JSON as received.
  - **Live config Structure view:** type badges from `release/components/nodeTypeStyle.ts`, Start and End markers, safe links for URLs, CodeBlock for code, and edges as "from → to (condition)".
  - **Used in:** Live config, Studio View config, run detail Input and Output, the approval dialog and JSON asset previews. Redaction is unchanged.
  - **Bundle:** main bundle +4.8 kB gzip (owner accepted).
  - **Limits:** folding is JSON only; a lazy language shows uncoloured until it loads.
- **Theme:** `tokens.css` supports System, Light and Dark (`data-theme` on `<html>`). An in-app choice is being added in the user menu by `build-tenant-switcher`; until then the Console follows the OS setting.
- **In-app user guide (since `ee34fbf`):**
  - **Route:** `/help` and `/help/:slug`, open to any signed-in user.
  - **Navigation:** a table of contents by nav group, search over titles and headings, deep links (`/help/runs#cancel`) and print styling.
  - **Content:** 12 Markdown pages in `frontend/console/src/help/content/`, rendered by react-markdown with raw HTML not rendered.
  - **Links:** every page header and the Studio toolbar have a "?" link. Header Help and footer Docs go to `/help`, and `VITE_DOCS_URL` overrides them only when set.
  - **Rule:** a chunk that changes user-visible behaviour updates its guide page (`CLAUDE.md`).
- **Permission gating (since `6421b0c`):**
  - **One matrix:** `src/auth/permissionMatrix.ts` maps every Console action to its permission code, and components call `useCanDo(action)`. A grep check keeps code strings out of every other file. Navigation and route guards use `PERMISSIONS` because they gate pages. This is UX only; the server still decides.
  - **Hidden when not allowed:** New queue; asset create, edit and delete; project create, edit and archive; persona assign and revoke; queue Add item and Re-queue; Studio chat; Promote. A page with nothing allowed shows `ReadOnlyNote`.
  - **Header and footer configuration:** dev defaults are in `frontend/console/.env.development` (see `.env.example`). The CI frontend step in `.github/workflows/ci.yml` sets real values. Environment and docs URL come from the repository variables `CONSOLE_ENVIRONMENT_NAME` and `CONSOLE_DOCS_URL`, which must be created in GitHub. The version comes from the tag or short commit, and the build from the run number.
- **Permissions (since `2f15809`):** every route except webhook fire needs a persona permission.
  - Reads need `workflows.view`.
  - Create, update, save-draft, restore, delete and triggers need `workflows.author`.
  - Promote and rollback need `workflows.promote`, and maker-checker still applies.
  - Author and creator come only from the validated caller.
  - A persona change applies on the next request.
  - `PermissionEnforcementIntegrationTests` fails on any new unprotected route.
- **Promotion rules:** environments come from `ref.EnvironmentCodes`. Whether an environment needs a separate approver is data (`RequiresSeparateApprover`); by default Dev doesn't, and Staging and Prod do. The server-side promotion gate checks the version and its declared credential scopes against `registry.AllowedCredentialScopes`.
- **Other:** workflows can be soft-deleted, and saves use optimistic concurrency.
- **Limits:**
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
  - none beyond the two above; run data is redacted since `2f15809`.

### Web API Gateway
- **Runs:** `/api/v1/runs` covers start, the list (with status, workflow, project and date filters, plus `nextCursor`), get, timeline, `cancel` and `rerun`. Rerun uses the currently promoted version and is refused (409) for a deleted workflow.
- **Other controllers:** Approvals, Projects, Queues, Assets, Personas, Dashboard, ConnectorCatalog, Session, DevAuth, and Studio's chat, chat sessions, layouts and collaboration.
- **Permissions:** database personas through `IPermissionChecker`. Seeded permissions include `runs.view`, `runs.start`, `runs.cancel`, `approvals.resolve`, `queues.manage` and `assets.manage`. Personas: Admin, Author, Approver, Viewer, Project Owner.
- **Tenant guards (`5d34093`):** queue create, all asset writes and project metrics validate project IDs, returning 404 for both missing and foreign IDs. A duplicate queue name returns 409.
- **Repair tool:** `src/AgentPlatform.WebApiGateway.RunStatusRepair` fixes run rows left stale before `4e160c6`. It previews by default; `--apply --confirm-database <name>` writes, and the shared database also needs `--allow-shared-database`.
- **Policies (since `2f15809`):** one `PermissionAuthorizationHandler` serves every policy:
  - CanStartRun and CanRerunRun (`runs.start`)
  - CanReadRun (`runs.view`)
  - CanCancelRun (`runs.cancel`: Admin, Project Owner, Author)
  - CanResolveApproval (`approvals.resolve`)
  - CanReadConnectorCatalog
  - CanViewWorkflow and CanAuthorWorkflow
  - Dashboard and project metrics need `runs.view`. `session/me` returns `permissionCodes`. Operator and `PlatformRoles` are gone.
- **Route guard:** `GatewayRouteEnumerationTests` fails on a route with neither a named policy nor an allow-listed reason. Projects, queues, assets and persona reads are open to any tenant member; whether to restrict them is an open owner decision. Their writes are checked inside the services.
- **Run data redaction:** run list and detail, timeline and approval detail pass through `IRunPayloadRedactor`, which wraps the shared `IRedactionFilter`.
  - Keys containing password, secret, apikey, authorization, credential, privatekey or connectionstring, or ending in `token`, become `[REDACTED]`.
  - Redaction runs before the 8,000-character cut and fails closed.
  - Stored data and rerun input are unchanged, and nobody sees unredacted payloads through the Gateway.
- **Dashboard (since `13a24e0`):** `GET /api/v1/dashboard/summary?windowDays=1..90&projectId=` needs `runs.view` (spec §19).
  - **Project filter:** `projectId` is optional, validated through `IProjectReader` (404 for an unknown or foreign project), and scopes run counts only. The other cards are tenant-wide and labelled "All projects".
  - **Runs:** Queued, Running (including Dispatched and Retrying) and Paused are current counts. Completed, Failed and Cancelled are counted by `RunHistory.CompletedAt` in the window.
  - **Approvals:** pending and breached counts are current. The median is a true median over tasks a person resolved in the window.
  - **Queues:** New, InProgress and Abandoned are current. Successful and Failed are counted by `EndedAt`, plus `averageProcessingSeconds`.
  - **Cost:** 64-bit token sums from `observability.CostLedger`.
  - **"Recorded sessions":** from `security.SessionRecordingIndex`.
  - **SQL guard:** the service runs read-only, tenant-scoped SQL, guarded by a no-writes test and a two-tenant test.
- **Secret Text assets (since `c448d26`, migration 0036):** `assets.Assets.IsSecret` (Text only). `PUT /api/v1/assets` takes `isSecret`; a secret value is write-only (at least 8 characters; omitting `textValue` keeps it; turning the flag off needs a new value). Reads return `isSecret`, `valueWithheld` and a null preview, with the value projected out in SQL. The Console shows "Secret value hidden" and has no reveal control. Credentials stay with the Credential Broker.
- **Run payload masking (since `c448d26`):** the Gateway masks secret asset values by value (the run's recorded asset lookup plus the tenant's current secret flags, including sub-workflow children through `[dt].Instances.ParentInstanceID`) in step details (`withheldProperties`), run detail (`inputWithheld`, `outputWithheld`), the timeline and the approval inbox, before redaction. Web addresses in step and run payloads lose their query string, fragment and userinfo (`?[query removed]`). Fails closed.
  - Limits (owner accepted, 2026-11-11): DTF history and `assets.Assets.TextValue` hold secret values in plain text at rest; Approvals-service payloads and Base64-transformed values are not masked; legacy sub-workflow runs with engine-generated child ids are fully withheld (owner: keep for now); the Gateway login needs SELECT on `[dt].Instances`.
- **Tool calling (since `a1894c8`):** `agent.invoke` runs agents that call tools with real Anthropic and OpenAI models through the LLM Gateway, using the project's provider key per call.
  - Message roles: system instructions in the system role, the task in user, tool calls in assistant, tool results in tool messages. A tool result never becomes a system instruction.
  - Malformed tool calls (bad JSON, missing id or name, duplicate id) and unknown or unpinned tools are refused and never dispatched; unsafe or duplicate ids become `dup_*`/`tc_*`.
  - Caps per agent version (`maxToolCallsPerResponse` 1–64, `maxToolCallsPerNode` 1–1000), frozen at publish; a run uses the lower of the version's cap and the tenant maximum (`GET`/`PUT /api/v1/agents/settings`, defaults 8 and 32). Migration 0038.
  - `POST /api/v1/tools/{toolId}/archive`; archived tools are refused at draft save, publish, promotion (`TOOL_ARCHIVED`) and run. Tool names must match `^[A-Za-z0-9_-]{1,64}# Platform status: what is implemented

The current state of `master`, written so an agent or engineer doesn't have to rediscover it.

- **Last updated:** 2026-11-07, at `master` `95b00d7`.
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
| Sign-in | A dev token issuer only (`DevAuthController`), with sign-in by name and a header tenant switch (since `90fdff4`). Real OIDC needs `build-identity-provider` and `build-console-sign-in` |
| Authorization | Database personas decide every Gateway and Registry route through `IPermissionChecker` (since `2f15809`). Tokens carry identity only (`sub`, `tenant_id`). The Console gates on `permissionCodes` from `session/me` |
| Agents as reusable objects | Definitions and API built (since `7ffd8b7`, migration 0033). Workflows run pinned agent versions with allow-listed tool calls through the `agent.invoke` node (since `d455d78`); real-model tool calling and the Agent Hub UI are still to come |
| Queue processing | Queues store items, but nothing consumes them (`build-queue-consumer`) |
| Reporting and operations views | Not built (tier 11) |

## Database
- **Shared dev database:** `.\SRI` / `AgentPlatformDev`, using Windows auth and `TrustServerCertificate=True`. It is set in each host's `appsettings.Development.json` under `ConnectionStrings`; for example, the Gateway's keys are `Gateway` and `WorkflowRegistry`. The base `appsettings.json` files deliberately have no connection string.
- **Migrations:** DbUp scripts in `src/AgentPlatform.DataModel.Migrations/Scripts/Schema`, `0001`–`0039`. Apply them with `dotnet run --project src/AgentPlatform.DataModel.Migrations -- --seed`; it is safe to re-run. Gaps in the numbering, such as 0022–0025, are expected.
- **Schemas:**
  - `ref`: codes, including run status, approval status and environments
  - `tenancy`: tenants, users, roles, permissions and role-permission mappings
  - `registry`: workflows, versions, promotions, triggers and allowed credential scopes
  - `execution`: `RunHistory`, idempotency keys and cancellation requests
  - `hitl`: approval tasks
  - `security`, `knowledge`, `connectors`, `observability` (including `CostLedger`)
  - `projects`, `queues`, `assets`
  - `studio`: chat, layouts and comments
  - `agents`: agents, versions, tools, tool versions and agent-tool links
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
  - `GET /api/v1/workflows/release-overview?projectId=&pageSize=&cursor=` (since `b12d733`): per workflow in the caller's tenant, the latest draft and the live version in each environment (version, promoted at, promoted by), plus `draftAheadOfLive`. Environments are read from `ref.EnvironmentCodes` and returned in the response. Paged: default 25, 1–100, an opaque `nextCursor`, and 400 for a bad cursor. Soft-deleted workflows are excluded. Needs `workflows.view`.
- **Design system (since `84ac4e7`):**
  - **Tokens:** one source, `frontend/design-tokens/tokens.css`, documented in its README. Changing a token restyles every page; for example, `--color-accent` changes buttons, tabs and the header mark.
  - **Classes in `index.css`:** `btn-primary`, `btn-secondary`, `btn-ghost`, `btn-danger` (solid, for confirming a destructive action), `btn-danger-text`, the `btn-sm` and `btn-icon` sizes, `toolbar`, `toolbar-group`, `tab-list` and `tab`.
  - **Components in `src/components/ui`:** `Button`, `PageHeader`, `Toolbar` and `ToolbarGroup`, `Tabs`, `EmptyState` and `Alert`. Every page and the Studio toolbar use them, with no hand-built tab lists, toolbars or raw colours left.
  - **Danger style:** `ConfirmDialog tone="danger"` for delete, archive, cancel run, roll back, workflow delete and persona revoke. Approval Reject submits with the danger button.
  - **Header (`src/components/chrome`):** product mark, tenant, environment badge, project picker, Help and a user menu.
  - **Footer:** version and build, environment, an "All systems" placeholder and Docs.
  - **Configuration:** `VITE_ENVIRONMENT_NAME`, `VITE_APP_VERSION`, `VITE_APP_BUILD` and `VITE_DOCS_URL`.
  - **Style guide:** `/dev/ui`, dev builds only, shows every token and component in light and dark.
  - **Hidden by permission:** every Console action, through `src/auth/permissionMatrix.ts` (see Permission gating).
- **Code viewer (since `95b00d7`):**
  - **Components:** `CodeBlock` and `JsonView` in `components/ui/`. They are hand-written, with no third-party highlighter. Tokens render as React elements, so content is escaped.
  - **Colours:** syntax colours are `--color-syn-*` tokens, AA in light and dark (`frontend/console/scripts/syntax-contrast.mjs`).
  - **Features:** line numbers, copy, wrap, collapsible JSON, and "Show N more lines". Expression, JavaScript, SQL and C# load on demand. JsonView changes only whitespace and shows invalid JSON as received.
  - **Live config Structure view:** type badges from `release/components/nodeTypeStyle.ts`, Start and End markers, safe links for URLs, CodeBlock for code, and edges as "from → to (condition)".
  - **Used in:** Live config, Studio View config, run detail Input and Output, the approval dialog and JSON asset previews. Redaction is unchanged.
  - **Bundle:** main bundle +4.8 kB gzip (owner accepted).
  - **Limits:** folding is JSON only; a lazy language shows uncoloured until it loads.
- **Theme:** `tokens.css` supports System, Light and Dark (`data-theme` on `<html>`). An in-app choice is being added in the user menu by `build-tenant-switcher`; until then the Console follows the OS setting.
- **In-app user guide (since `ee34fbf`):**
  - **Route:** `/help` and `/help/:slug`, open to any signed-in user.
  - **Navigation:** a table of contents by nav group, search over titles and headings, deep links (`/help/runs#cancel`) and print styling.
  - **Content:** 12 Markdown pages in `frontend/console/src/help/content/`, rendered by react-markdown with raw HTML not rendered.
  - **Links:** every page header and the Studio toolbar have a "?" link. Header Help and footer Docs go to `/help`, and `VITE_DOCS_URL` overrides them only when set.
  - **Rule:** a chunk that changes user-visible behaviour updates its guide page (`CLAUDE.md`).
- **Permission gating (since `6421b0c`):**
  - **One matrix:** `src/auth/permissionMatrix.ts` maps every Console action to its permission code, and components call `useCanDo(action)`. A grep check keeps code strings out of every other file. Navigation and route guards use `PERMISSIONS` because they gate pages. This is UX only; the server still decides.
  - **Hidden when not allowed:** New queue; asset create, edit and delete; project create, edit and archive; persona assign and revoke; queue Add item and Re-queue; Studio chat; Promote. A page with nothing allowed shows `ReadOnlyNote`.
  - **Header and footer configuration:** dev defaults are in `frontend/console/.env.development` (see `.env.example`). The CI frontend step in `.github/workflows/ci.yml` sets real values. Environment and docs URL come from the repository variables `CONSOLE_ENVIRONMENT_NAME` and `CONSOLE_DOCS_URL`, which must be created in GitHub. The version comes from the tag or short commit, and the build from the run number.
- **Permissions (since `2f15809`):** every route except webhook fire needs a persona permission.
  - Reads need `workflows.view`.
  - Create, update, save-draft, restore, delete and triggers need `workflows.author`.
  - Promote and rollback need `workflows.promote`, and maker-checker still applies.
  - Author and creator come only from the validated caller.
  - A persona change applies on the next request.
  - `PermissionEnforcementIntegrationTests` fails on any new unprotected route.
- **Promotion rules:** environments come from `ref.EnvironmentCodes`. Whether an environment needs a separate approver is data (`RequiresSeparateApprover`); by default Dev doesn't, and Staging and Prod do. The server-side promotion gate checks the version and its declared credential scopes against `registry.AllowedCredentialScopes`.
- **Other:** workflows can be soft-deleted, and saves use optimistic concurrency.
- **Limits:**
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
  - none beyond the two above; run data is redacted since `2f15809`.

### Web API Gateway
- **Runs:** `/api/v1/runs` covers start, the list (with status, workflow, project and date filters, plus `nextCursor`), get, timeline, `cancel` and `rerun`. Rerun uses the currently promoted version and is refused (409) for a deleted workflow.
- **Other controllers:** Approvals, Projects, Queues, Assets, Personas, Dashboard, ConnectorCatalog, Session, DevAuth, and Studio's chat, chat sessions, layouts and collaboration.
- **Permissions:** database personas through `IPermissionChecker`. Seeded permissions include `runs.view`, `runs.start`, `runs.cancel`, `approvals.resolve`, `queues.manage` and `assets.manage`. Personas: Admin, Author, Approver, Viewer, Project Owner.
- **Tenant guards (`5d34093`):** queue create, all asset writes and project metrics validate project IDs, returning 404 for both missing and foreign IDs. A duplicate queue name returns 409.
- **Repair tool:** `src/AgentPlatform.WebApiGateway.RunStatusRepair` fixes run rows left stale before `4e160c6`. It previews by default; `--apply --confirm-database <name>` writes, and the shared database also needs `--allow-shared-database`.
- **Policies (since `2f15809`):** one `PermissionAuthorizationHandler` serves every policy:
  - CanStartRun and CanRerunRun (`runs.start`)
  - CanReadRun (`runs.view`)
  - CanCancelRun (`runs.cancel`: Admin, Project Owner, Author)
  - CanResolveApproval (`approvals.resolve`)
  - CanReadConnectorCatalog
  - CanViewWorkflow and CanAuthorWorkflow
  - Dashboard and project metrics need `runs.view`. `session/me` returns `permissionCodes`. Operator and `PlatformRoles` are gone.
- **Route guard:** `GatewayRouteEnumerationTests` fails on a route with neither a named policy nor an allow-listed reason. Projects, queues, assets and persona reads are open to any tenant member; whether to restrict them is an open owner decision. Their writes are checked inside the services.
- **Run data redaction:** run list and detail, timeline and approval detail pass through `IRunPayloadRedactor`, which wraps the shared `IRedactionFilter`.
  - Keys containing password, secret, apikey, authorization, credential, privatekey or connectionstring, or ending in `token`, become `[REDACTED]`.
  - Redaction runs before the 8,000-character cut and fails closed.
  - Stored data and rerun input are unchanged, and nobody sees unredacted payloads through the Gateway.
- **Dashboard (since `13a24e0`):** `GET /api/v1/dashboard/summary?windowDays=1..90&projectId=` needs `runs.view` (spec §19).
  - **Project filter:** `projectId` is optional, validated through `IProjectReader` (404 for an unknown or foreign project), and scopes run counts only. The other cards are tenant-wide and labelled "All projects".
  - **Runs:** Queued, Running (including Dispatched and Retrying) and Paused are current counts. Completed, Failed and Cancelled are counted by `RunHistory.CompletedAt` in the window.
  - **Approvals:** pending and breached counts are current. The median is a true median over tasks a person resolved in the window.
  - **Queues:** New, InProgress and Abandoned are current. Successful and Failed are counted by `EndedAt`, plus `averageProcessingSeconds`.
  - **Cost:** 64-bit token sums from `observability.CostLedger`.
  - **"Recorded sessions":** from `security.SessionRecordingIndex`.
  - **SQL guard:** the service runs read-only, tenant-scoped SQL, guarded by a no-writes test and a two-tenant test.
- **Secret Text assets (since `c448d26`, migration 0036):** `assets.Assets.IsSecret` (Text only). `PUT /api/v1/assets` takes `isSecret`; a secret value is write-only (at least 8 characters; omitting `textValue` keeps it; turning the flag off needs a new value). Reads return `isSecret`, `valueWithheld` and a null preview, with the value projected out in SQL. The Console shows "Secret value hidden" and has no reveal control. Credentials stay with the Credential Broker.
- **Run payload masking (since `c448d26`):** the Gateway masks secret asset values by value (the run's recorded asset lookup plus the tenant's current secret flags, including sub-workflow children through `[dt].Instances.ParentInstanceID`) in step details (`withheldProperties`), run detail (`inputWithheld`, `outputWithheld`), the timeline and the approval inbox, before redaction. Web addresses in step and run payloads lose their query string, fragment and userinfo (`?[query removed]`). Fails closed.
  - Limits (owner accepted, 2026-11-11): DTF history and `assets.Assets.TextValue` hold secret values in plain text at rest; Approvals-service payloads and Base64-transformed values are not masked; legacy sub-workflow runs with engine-generated child ids are fully withheld (owner: keep for now); the Gateway login needs SELECT on `[dt].Instances`.
. Cross-project agent pins within a tenant are allowed (§21).
  - Limits: archive is irreversible and open to `tools.manage`; refused calls don't count toward the caps; `harness.turn` has no tools; the Studio caps block gets a 403 for non-admins (all owner-approved follow-ups in `build-library-console`).
- **Project access follows membership (since `55284b5`):** a user can view, run, author or chat in a project only as a member (`projects.ProjectMembers`) or as a tenant Admin (`personas.manage`). One check, `IProjectAccessPolicy`/`SqlProjectAccessPolicy` (ProjectsService), is used by the Gateway, the Registry (`ProjectAccessFilter`) and the Approvals API (`IApprovalProjectAccess`). Lists are filtered server-side; an item in a project you cannot reach returns the same 404 as a missing one. Resources with no project are unchanged.
  - Creating a project makes the creator its Project Owner member. Update, archive, restore and membership writes need `projects.manage` plus Admin or owner of that project. Member personas: Project Owner, Author, Approver, Viewer.
  - Routes: `GET /api/v1/admin/users` (Admin only; the only route returning email), `GET /api/v1/admin/personas/holders`, `POST /api/v1/projects/{id}/restore`, `GET /api/v1/projects?status=archived`. Revoking the last Admin returns 409 `LastAdmin`.
  - Migration 0039 backfills membership (highest tenant persona, never Project Owner); DevSeed/0005 covers seeded projects.
  - Console: Users page (Configure, Admin only), persona assignment by name, persona holders, project Members tab, archived projects with restore.
  - Known limits: agents and tools are not membership-gated yet (`build-agent-sharing`); about a 2,000-project ceiling per user on lists; no last-owner guard; approval notifications still reach non-member approvers (`build-membership-hardening`).
- **LLM provider settings (since `6c77e95`, migration 0037, spec §9):**
  - Routing lives in `llm.Routes` and `llm.RouteChainEntries`: per tenant, a logical alias or complexity hint maps to an ordered fallback chain of (provider, model id, context window, prices per 1K input and output tokens, enabled). `IModelRoutingPolicy` reads it through a 30 s cache; a tenant with no rows falls back to appsettings `LlmRouting:*`. The dev tenant is seeded by `DevSeed/0004` (classification and the `standard` and `high-accuracy` aliases on Anthropic, `default` on the fake provider).
  - Provider API keys per (tenant, project, provider), with an optional tenant default, in `llm.ProjectProviderKeys` and `llm.TenantProviderKeys` (metadata only). Secrets are in Vault, or AES-256-GCM ciphertext bound to their scope with the key-encryption key `LlmGateway:ProviderKeys:KeyEncryptionKey`; with neither, keys cannot be set. Write-only: only "set", the last 4 characters and the date are shown. Per call: project key, then tenant default (skipped when `llm.TenantSettings.RequireProjectKeys` is on), else `ProviderKeyMissing`. Applied per request. The old platform-wide key (`LlmProviderKeys:*`) is retired (owner, 2026-11-12).
  - `observability.CostLedger` gains `ProjectId`, `UserId` and `ProviderKeyRef`; `execution.RunHistory` gains `StartedByUserId`; trigger runs record `TriggerId`. Studio chat accepts `workflowId` for attribution.
  - Endpoints: `GET/POST /api/v1/llm/routes`, `PUT/DELETE /api/v1/llm/routes/{kind}/{key}`, `GET/PUT /api/v1/llm/settings`, `GET /api/v1/llm/provider-keys`, `PUT/DELETE /api/v1/llm/provider-keys/{provider}` (tenant Admin); `GET /api/v1/projects/{id}/llm/provider-keys`, `PUT/DELETE .../{provider}` (Admin or the project's Project Owner); `GET /api/v1/usage` (`usage.view`; Project Owners see their own projects). Permissions `llm.settings.manage` and `usage.view`.
  - Console: Configure > Models, the project AI keys and Usage tabs.
  - Known limits: project keys now also follow membership (`55284b5`); Vault tested only against a mock; changes reach the other host within 30 s; one key-encryption key at a time; with project keys required, a fake-first chain still answers.
- **Agent invoke (since `d455d78`):** node type `agent.invoke` runs one pinned, Published agent version (`AgentId`, `AgentVersionId` as literal GUIDs, never bindable or "latest"; optional bindable `TaskInput`). One executor registration, no orchestration change, no migration.
  - Tools: the Harness gets the version's tool schemas; every call is checked against the pinned allow-list in the Harness and again in `PinnedToolBinding`. Connector, operation and credential scope come only from the pinned ToolVersion; arguments must match the declared keys and types. Refused calls go back to the model and never reach a connector. Caps: 8 tool calls per model response, 32 per node (code defaults).
  - Limits: MaxIterations (ToolFailure), MaxContextTokens (Validation), run token budget (Transient). The version's model alias goes through Gateway routing (`LlmRouting:TenantModelAliases`, then `LlmRouting:ModelAliases`).
  - Step output carries up to 50 redacted tool-call records (2,000 characters each); usage is attributed to the step through `CostLedger.NodeKey`.
  - Promotion gate: pins resolved through `IAgentPinResolver`; issues AGENT_PIN_INVALID, AGENT_PIN_NOT_FOUND, AGENT_VERSION_NOT_PUBLISHED, AGENT_ARCHIVED, TOOL_VERSION_NOT_PUBLISHED, TOOL_VERSION_NOT_FOUND, SCOPE_NOT_ALLOWED; tool credential scopes are declared on promote.
  - Studio: Agent step with a Published-only version picker (`IAgentCatalogClient`, `GET /api/v1/agents`) and a mocked simulation.
  - Known limits: the real Anthropic and OpenAI adapters don't carry tool schemas or calls yet (only the fake provider); only HttpApi has an argument mapping; caps aren't configurable; the prompt is one user message; `agents.view` isn't in the Console permission matrix; an archived tool isn't refused.
- **Run step details (since `cddd533`):** `GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N` under `CanReadRun`, tenant from claims, read on demand (not part of the polled timeline).
  - Returns the step's input (`{"properties":{...},"previousOutput":...}`), output, `attempts[]` (attempt, maxAttempts or null for old history, times, outcome, error) and LLM usage (provider, model, tokens, cost, totals). `usageRecorded:true` with `usage:null` means no LLM calls; `usageRecorded:false` means "Not recorded for this run".
  - Payloads and attempts come from the existing DTF history (`RunHistoryParser.ExtractStep`); usage comes from `observability.CostLedger.NodeKey` (migration 0035, nullable, no backfill), written by the LLM Gateway. `NodeKey.FromNodeId` in `LlmGateway.Domain` is the one node-id-to-Guid function. A visit owns the ledger rows between its first attempt's start and last attempt's end.
  - Redaction runs before the 8,000-character cut and fails closed (`inputWithheld`/`outputWithheld`); JSON held inside string values is redacted recursively; the shared filter now catches `Bearer`, `Basic` and JWT tokens and quoted assignments, plus webhookUrl, signature and `sig` keys. Errors are cut at 500 characters, at most 100 calls are listed, and one identical 404 covers a foreign run and an unknown run, node or visit. A non-numeric `visit` gives 400.
  - Limits: capability URLs and query-string keys in Url properties are only partly redacted; Text assets have no secret flag; a purely alphabetic `Basic` token is missed; each request parses the full history.
- **Tenant switching (since `90fdff4`):**
  - `GET /api/v1/session/tenants` returns the caller's own memberships (tenantId, tenantName, personas, isCurrent), from validated claims only, ordered by name.
  - Dev only, behind the same gate as the dev issuer (Development or `Auth:EnableDevTokenIssuer=true`), and 404 elsewhere:
    - `POST /api/v1/dev-auth/switch-tenant` `{tenantId}` issues a fresh 15-minute dev token for a tenant the caller belongs to. A non-member or unknown tenant gets the same 404, and no membership is ever created.
    - `GET /api/v1/dev-auth/users` lists users and their tenants by name for the dev sign-in page.
  - Limits: the dev switch also acts as token renewal and successful switches are not logged. `build-console-sign-in` replaces it.
- **Interim trigger caller:** a trigger may start only its own workflow, never a soft-deleted one, and never rerun, read or cancel. `build-identity-provider` removes it.
- **Limits:**
  - the shared redaction filter misses `Bearer <token>` with a space;
  - dashboard queries have no per-family timing log and no cancellation;
  - `EfChatSessionStore.CreateSessionAsync` does not validate the project ID.

### Agent Catalog (since `7ffd8b7`, hardened in `894d497` and `6b1a3ac`)
- **What it is:** reusable, versioned agent and tool definitions (spec §21) in `AgentPlatform.AgentCatalog.{Domain,Application,Infrastructure}`, hosted by the Gateway. Workflows run agents through `agent.invoke`, with tool calls on real models (see Agent invoke and Tool calling below).
- **Endpoints:**
  - `/api/v1/agents`: list, get and get version need `agents.view`. Create, save draft and archive need `agents.manage`. `POST versions/{id}/publish` needs `agents.publish`.
  - `/api/v1/tools`: list, get and `GET versions/{id}` need `agents.view`. Create and save draft need `tools.manage`. `POST versions/{id}/publish` needs `tools.publish`.
  - Version reads return an `ETag` (the row version). Both publish routes require it as `If-Match`: missing gives 428, malformed 400, and stale 409 with nothing changed.
- **Permissions:** `agents.view` for all personas; `agents.manage` and `tools.manage` for Admin, Project Owner and Author; `agents.publish` and `tools.publish` for Admin, Project Owner and Approver.
- **Tables:** the `agents` schema (migrations 0033 and 0034). `AgentVersions` and `ToolVersions` carry `[RowVersion]`, and `ToolVersions` captures the tool name and description at publish.
- **Rules:**
  - Published versions are immutable, enforced by SQL triggers. Editing one creates the next draft, with one draft per definition.
  - **An agent draft may pin only Published tool versions** (owner decision 2026-11-11), so a reviewer's view cannot change underneath them. SQL also refuses publishing an agent with a Draft pin.
  - **Maker-checker:**
    - The author of a tool version that writes or has a credential scope cannot publish it.
    - An agent version cannot be published by its author when a pinned tool writes or has a credential scope, nor by the author of any such pinned tool.
    - These checks run under the row lock, and triggers repeat them.
  - **Publish takes the row version the reviewer saw**, compared after the server's lock, so exactly the reviewed content is published.
  - **Other rules:**
    - The tool name and description the model sees are frozen at publish.
    - Pinned tools must be in the same tenant, and connector types are checked against `connectors.ConnectorRegistry`.
    - Tools hold only a credential target and scope, never a secret; secret-looking JSON is refused.
    - Foreign IDs get the same 404 as missing ones.
- **Limits:**
  - A tool's side effect is still declared by its author; connector-declared side effects are planned with connector expansion (tier 12).
  - `GET agents/versions/{id}` also returns drafts, so `build-agent-invoke` must refuse a Draft at run time.
  - The model-alias list and limits in Gateway `appsettings.json` are placeholders.

### Projects, Queues, Assets, Identity and Access
- **Status:** built (tier 4) with services and Gateway controllers.
- **Open revision items** (`build-console-orchestrator-modules`, Needs Revision): no project-switcher scoping and missing tests (the Assets bugs and the queue gaps are fixed). These are split into `build-console-module-fixes`, `build-queue-operations`, `build-project-scoping` and `build-console-module-tests`.

### Queues (since `510cc84`)
- **Re-queue:** `POST /api/v1/queues/{queueId}/items/{itemId}/requeue` moves a Failed or Abandoned item back to New. It needs `queues.manage`, resets retries, clears the claim and times, and keeps the last error. Responses: 204, 403, 404 (unknown, foreign or other-queue item), 409 (wrong state).
- **Items:** `GET /api/v1/queues/{queueId}/items?page=&pageSize=&status=` returns `{ items, totalCount, page, pageSize }`, with `retryCount`, `exceptionMessage`, `startedAt` and `endedAt` per item. Queue summaries include `abandonedCount`.
- **Stale claims:** a crashed worker's item is retried automatically while retries remain (back to New, "worker stopped" as the last error). Once retries run out it becomes `Abandoned`, keeping the dead worker's claim so a late reply is refused, and waits for a manual re-queue.
- **Console:** add-item dialog, re-queue on Failed and Abandoned rows, a status filter, paging, and 5-second polling that merges by item and pauses on a hidden tab.
- **Limits:**
  - retry history is the current count plus the last error;
  - buttons show to users without `queues.manage`, who get the server's 403;
  - queue counts refresh only after an action;
  - nothing consumes queue items yet (`build-queue-consumer`).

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
  - **Shared client:** `studio/api/runsClient.ts` (`IWorkflowRunControlClient` and `IRunTimelineReadClient`) is the one runs client. Studio no longer has a run panel; Test run opens the run in Runs.
  - **Browser test:** `e2e/run-lifecycle.spec.ts` covers start, watch, cancel and run again. It runs only with `E2E_REAL_STACK=1` and `E2E_WORKFLOW_NAME` set, and the preview needs `VITE_GATEWAY_URL` at start-up.
- **Approvals, since `b77aee6`:**
  - **Inbox (`/approvals`):** Pending and Resolved tabs, held in `?view=`. Pending rows show the step, workflow and version, a run link, the real assignee and the SLA, with overdue flagged. Resolved rows show the decision, resolver, comment and time.
  - **Review dialog:** shows the run input and preceding output as the Gateway returns them, with a notice when they were shortened. A rejection needs a comment and says it ends the run `Cancelled`.
  - **Errors:** 403, 404 and 409 each get their own clear message.
  - **Idempotency:** the resolve key is the task plus the page load, so a double-click collides while a second tab or person gets 409. Spec §1 still says task ID alone.
  - **Run detail:** a paused run's banner names the real assignee and step.
  - **Browser tests:** `e2e/approval-inbox.spec.ts` and `e2e/double-resolve-race.spec.ts`. They run only with `E2E_REAL_STACK=1`, `E2E_APPROVAL_WORKFLOW_NAME` (a promoted workflow with an `approval.human` node assigned to `role:Approver`) and `E2E_APPROVER_USER_ID` (a second Approver user).
- **Release, since `b12d733`:**
  - **Environments list:** one row per workflow, with a column per environment from the Registry overview, "Load more" paging, and a project filter with an explicit "All projects". "Newer draft" means the latest draft is not live there; it is not a pending approval.
  - **Workflow release page:** tabs held in the URL. Live config shows the read-only promoted graph and JSON per environment. Versions has history, compare and restore. Promotions has promote, roll back, the promotion check and who promoted what. Triggers has schedules and webhooks. Links go to Runs and to the draft in Studio.
  - **Who can promote:** `useCanPromote` reads `workflows.promote`. The server's maker-checker and separate-approver rules still apply.
  - **Moved panels:** `VersionHistoryPanel`, `PromotionPanel`, `GraphDiffView`, `ReadOnlyGraphView` and `TriggersPanel` live in `src/release/components`, one copy each.
  - **Browser test:** `e2e/release-console.spec.ts`, with `E2E_REAL_STACK=1`, `E2E_WORKFLOW_ID` and `E2E_WORKFLOW_NAME`. The preview origin must be allowed through `Cors:AdditionalOrigins`.
  - **Gitignore:** `.gitignore` ignores `[Rr]elease/` build folders, with a negation for `src/release`. Check that new files there are tracked.
- **Run detail (since `cddd533`):** the workflow graph of the exact version the run used (Studio's `GraphCanvas` in read-only mode) on the left, details and timeline on the right, with a resizable divider and a collapsible timeline.
  - Overlay: done, running, failed, waiting for approval, waiting on a timer, retrying, cancelled and not reached, each with an icon and outline as well as colour, plus taken edges and a legend. Selection is held in `?step=` and linked to the timeline.
  - Step details drawer: Previous/Next and arrow keys; status, timing, input, output, attempts ("Attempt 2 of 3"), model, tokens and cost, errors and approval details. It reads when opened and refreshes every 5 seconds only while the step is live and the tab is visible. No raw view.
  - Limits: a `workflow.call` links to the called workflow because sub-workflows share the parent's run ID; taken edges and timer waits are inferred from the timeline; node positions use the workflow's current saved layout. Browser test `e2e/run-visualizer.spec.ts` (real stack only).
- **Project scope (since `361234f`):** held in the URL as `?projectId=` (shared `useProjectScope` hook; `ProjectDropdown` with an explicit "All projects", sent to the server as an unscoped query). Used by Dashboard, Workflow Studio, Environments, Runs, Queues and Assets; Projects uses `/projects/:projectId`. Nav links to these pages carry the current project. No stored selection (the localStorage store is gone). Known limit: Studio's asset picker narrows the tenant asset list on the client.
- **Brand (since `ec86101`):** the Console is **Swyft** (tagline "Agent orchestration"). Header: the gold chip logo, a divider and the name on a red band (`#D71E28`) with a gold rule, identical in light and dark. Light mode is warm paper with a red accent; dark mode is graphite with a gold accent, red only in the band. Public Sans and IBM Plex Mono are bundled, woff2 only (`src/theme/fonts.css`). Running badges, the run graph's running state and informational alerts use a blue info tone, and the Studio approval step is gold, so red means only the brand and errors. Danger buttons are outlined and danger pills lead with a cross. Every text pair meets WCAG AA (`frontend/console/scripts/contrast.mjs`). Code names, routes and packages are unchanged.
- **Header (since `90fdff4`):** brand on the left; on the right the environment badge, the tenant menu and the user menu.
  - **Tenant menu:** lists only the caller's memberships, and with one membership shows just the name. Switching goes through `useAuth().switchTenant` (the seam `build-console-sign-in` replaces), clears the selected project, remounts pages and lands on the Dashboard. The token stays in memory.
  - **User menu:** Profile (placeholder), Help (the in-app guide, or the `VITE_DOCS_URL` override), Theme (System / Light / Dark, stored in localStorage `console.theme` and applied before first paint; System is the default) and Sign out.
  - **Project selector:** in the Projects page header and the Workflow Studio toolbar's Project group, not the header.
  - **Dev sign-in:** pick a user by name and email, then a tenant by name. No IDs are shown.
- **Permissions (since `2f15809`):** guards, nav and action buttons use `permissionCodes` through `auth/permissions.ts` (`useHasPermission`). Nothing reads a token role, and `noRoleClaim.test.ts` enforces that. While the codes load, nothing is offered; a failed lookup fails closed with a message. The dev sign-in has no role picker. This is UX only, and the server re-checks every call.
- **Assets and Projects (since `ee59b27`):**
  - Assets: Edit, with name, type and scope fixed. New asset never overwrites, and a taken name gives 409. A Scope column shows each row's scope.
  - Delete uses the row's own project and asks for confirmation, and failures show an alert.
  - Form values are validated before sending, and the server returns 400 for bad input.
  - Projects: Archive asks for confirmation and shows failures.
- **Workflow Studio:**
  - **Toolbar:** Undo, Redo, Connect, Layout, Test run, Promote…, Save version and More. More holds View config, "Restore a recent version…", templates, comments, activity and the sample loader.
  - **Test run** (since `a3958b3`) opens a dialog that reads which version is promoted to Dev. If nothing is promoted, it offers the release page's Promotions tab. If the canvas differs from the promoted version, it warns and offers "Promote…" or "Run the promoted version anyway". The JSON input is checked before sending and remembered per workflow for the browser tab's session; Enter on Run reuses it, and the run opens in Runs. Test run never runs the canvas draft.
  - **Promote…** opens `/release/workflows/:id?tab=promotions`. **Save version** is disabled while the draft loads.
  - Canvas, palette, properties, validation, simulation, AI chat, comments, templates, import and delete.
- **Limits:**
  - the Test run unsaved-edits check compares graph JSON, so edits that only move nodes are not flagged; Test run always targets Dev;
  - the full Console suite is flaky under load: 7–17 different files fail in full runs and pass alone (`build-console-module-tests` fixes this);
  - dev seed `DevSeed/0003` adds a second tenant (Acme Corp) and one user per persona (Alice Admin, Aaron Author, Priya Owner, Maya Approver, Victor Viewer, Olivia Owner, Grace Admin, all @agentplatform.local); apply it with `--seed`;
  - the Studio Project group renders empty when the user has no projects, and the tenant badge briefly shows the raw tenant ID while the session loads;
  - "All systems" in the footer is a placeholder (`build-operations-console`);
  - browser specs were not re-run after the design system markup changes.

## Known test state (2026-11-07)
- **Full backend suite:** 1,131 of 1,134 passed on the run-status-sync branch.
- **IdentityAccess:** 2 `PersonaSeedDataIntegrationTests` fail on any database other than `AgentPlatformDev`.
- **Timing-sensitive:** `CancelRestartReplayTests` occasionally fails.
- **Worker binaries:** set `WORKER_FORCE_BUILD` in CI so the replay harness doesn't reuse a stale Worker binary.
