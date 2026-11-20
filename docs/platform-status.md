# Platform status: what is implemented

The current state of `master`, written so an agent or engineer doesn't have to rediscover it.

- **Last updated:** 2026-11-07, at `master` `95b00d7`; the Secrets section was added 2026-11-18 and merged at `19484d52`. The connector credentials and Audit work was merged 2026-11-19 at `03c9da80`.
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
- **Migrations:** DbUp scripts in `src/DataModel/AgentPlatform.DataModel.Migrations/Scripts/Schema`, `0001`–`0059` on master (last is `0059`). Apply them with `dotnet run --project src/DataModel/AgentPlatform.DataModel.Migrations -- --seed`; it is safe to re-run. Gaps in the numbering, such as 0022–0025, are expected.
- **Schemas:**
  - `ref`: codes, including run status, approval status and environments
  - `tenancy`: tenants, users, roles, permissions and role-permission mappings
  - `registry`: workflows, versions, promotions, triggers and allowed credential scopes
  - `execution`: `RunHistory`, idempotency keys and cancellation requests
  - `hitl`: approval tasks
  - `security` (including `CredentialLeases`, 0049), `knowledge`, `connectors`, `observability` (including `CostLedger`)
  - `audit` (0050): the shared append-only audit store
  - `projects`, `queues`, `assets`
  - `studio`: chat, layouts and comments
  - `agents`: agents, versions, tools, tool versions and agent-tool links
- **Engine schema:** DTF uses schema `dt` with task hub `AgentPlatform`. Tests use private schemas so they never steal dev runs.
- **Run statuses:** eight values in `ref.RunStatusCodes`. Never add a ninth.

## Services and how they connect
Three executables, one per trust zone (since the Platform API consolidation, `build-platform-api-consolidation`):

| Host | Dev address | Role |
|---|---|---|
| `PlatformApi` | `http://localhost:5000` | The Web API Gateway, Workflow Registry and Approvals routes in one host; the only API the Console calls. Runs the trigger scheduler (lease `platformapi:trigger-scheduler`) and SLA escalations (lease `platformapi:sla-escalations`) as background services. Service routes under `/internal/v1` |
| `AgentRunner.Worker` | no port | The DTF worker that executes runs (serves `Dev` by default). Calls `/internal/v1/approval-tasks` and `/internal/v1/approval-tasks/cancel-for-run` with RS256 service tokens it signs itself (5-minute lifetime). With a vault configured its private key is `service-auth/runner-private-key` (never generated outside Development); the Platform API reads only `service-auth/runner-public-key` |
| `CredentialBroker.Api` | `http://localhost:8443` | Short-lived, run-scoped credential leases. **Authenticates every caller** with a signed Runner assertion and a `svc.credentials.*` permission (before that branch its routes authenticated nobody). Its dev backend is in memory unless `Secrets:Provider=Development` seeds a tenant-bound credential; production uses a vault adapter (see Secrets). It needs the Runner PUBLIC key (`service-auth/runner-public-key` under its own vault prefix, or `ServiceAuth:PublicKeyPath` in dev) |
| Console (Vite) | `5173`, or the next free port | React UI. It proxies to the Platform API through `VITE_GATEWAY_URL` |

- **Leases:** each lease is an `sp_getapplock` session lock on a dedicated non-pooled connection, so exactly one instance runs each job; the trigger fire ledger (`registry.TriggerFireLog`) and an idempotency key prevent double fires during takeover. The Gateway-to-Registry and Gateway-to-Approvals HTTP hops are now in-process calls; Registry and Approvals URLs are gone from configuration.
- **Callers:** every request resolves to one principal: a **user** (dev HS256 issuer today, Keycloak later; permissions from personas) or a **service** (separate issuer, audience and asymmetric key; permissions from the service account's `svc.*` set). User routes refuse service principals; `/internal/v1` refuses users (a genuine user token gets 403). Service permissions are read only from `tenancy.ServiceAccountPermissions` (migration 0040); `app_role` cannot write those tables (migration 0041). Seeded accounts: `agent-runner` (`svc.approval-tasks.create`, `svc.approval-tasks.cancel-for-run`, and `svc.credentials.lease`, `svc.credentials.revoke`, `svc.credentials.probe`, used only at the Credential Broker) and `trigger-scheduler` (`svc.runs.start-for-trigger`, in process only: the trigger's own workflow and tenant, audited under that name with the run's `TriggerId`). A service token carries one acting tenant, checked against the run; a foreign run and a missing run both return 404. The route-enumeration test fails on any route without a principal kind and a permission.
- **Network rule (`docs/network-isolation-design.md`, three zones):** the public ingress routes only `/api/v1` and `/health`, never `/internal/v1`. The Platform API never calls the Credential Broker or the Runtime; the execution plane calls out.
- **Known limits:** twelve user GET routes (session tenants and me; projects, members, queues, queue items, assets, personas, assigned personas; three approval-task reads) are authenticated-only and tenant- or membership-scoped, with no view permission yet (follow-up: `projects.view`, `queues.view`, `assets.view`, `personas.view`, `approvals.view`). The per-host SQL login split is documented but not provisioned (one login in dev). The Platform API trusts one service public key, so rotating it needs a coordinated restart. `/internal/v1` shares port 5000; there is no Platform API egress policy and no `infra/k8s/overlays` yet, and the isolation scripts have not been run in a cluster.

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
  - **Components in `src/shared/ui`:** `Button`, `PageHeader`, `Toolbar` and `ToolbarGroup`, `Tabs`, `EmptyState` and `Alert`. Every page and the Studio toolbar use them, with no hand-built tab lists, toolbars or raw colours left.
  - **Danger style:** `ConfirmDialog tone="danger"` for delete, archive, cancel run, roll back, workflow delete and persona revoke. Approval Reject submits with the danger button.
  - **Header (`src/app/chrome`):** product mark, tenant, environment badge, project picker, Help and a user menu.
  - **Footer:** version and build, environment, an "All systems" placeholder and Docs.
  - **Configuration:** `VITE_ENVIRONMENT_NAME`, `VITE_APP_VERSION`, `VITE_APP_BUILD` and `VITE_DOCS_URL`.
  - **Style guide:** `/dev/ui`, dev builds only, shows every token and component in light and dark.
  - **Hidden by permission:** every Console action, through `src/features/auth/permissionMatrix.ts` (see Permission gating).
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
  - **Content:** 12 Markdown pages in `frontend/console/src/features/help/content/`, rendered by react-markdown with raw HTML not rendered.
  - **Links:** every page header and the Studio toolbar have a "?" link. Header Help and footer Docs go to `/help`, and `VITE_DOCS_URL` overrides them only when set.
  - **Rule:** a chunk that changes user-visible behaviour updates its guide page (`CLAUDE.md`).
- **Permission gating (since `6421b0c`):**
  - **One matrix:** `src/features/auth/permissionMatrix.ts` maps every Console action to its permission code, and components call `useCanDo(action)`. A grep check keeps code strings out of every other file. Navigation and route guards use `PERMISSIONS` because they gate pages. This is UX only; the server still decides.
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
- **Connector credentials (merged at `03c9da80`):** `DefinitionToolRuntime`: for a credentialed connector call it mints a Broker token (`ServiceTokenIssuer.MintForBroker`, 2 minute lifetime, tenant from the validated run scope, `host` claim added), leases the secret, delivers it to the HttpApi engine for that one call, writes the required `runner.connector.secret-delivered` audit row (no value), and revokes the lease at step end on every path. `ConnectionTestWorker` does the same with a run-less probe lease for an Active revision (a Draft is probed without a credential). `CredentialBrokerBaseAddress` must be https outside Development and Test unless loopback. The legacy `toolkit.http` and `notify.webhook` node path still checks out a lease but sends no credential to the target.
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
- **Repair tool:** `src/WebApiGateway/AgentPlatform.WebApiGateway.RunStatusRepair` fixes run rows left stale before `4e160c6`. It previews by default; `--apply --confirm-database <name>` writes, and the shared database also needs `--allow-shared-database`.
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
  - `POST /api/v1/tools/{toolId}/archive`; archived tools are refused at draft save, publish, promotion (`TOOL_ARCHIVED`) and run. Tool names must match `^[A-Za-z0-9_-]{1,64}$`. Cross-project agent pins within a tenant are allowed (§21).
  - Since `87b0971` (Agent Hub): archive and unarchive need `tools.archive` (Admin only); every call the model makes, refused, malformed or unknown included, uses one call from both caps; an exhausted loop (`MaxIterationsExceeded`) fails as Validation and is not retried. Caps still restart on a loop-back visit and on a worker-crash re-run; there is no run-wide tool-call limit (spec gap). `harness.turn` has no tools.
- **PDF document reading (since `bb3d7c58`):** built-in connector `Documents` with operation `read_document` (embedded manifest `Documents.connector.json`, `HasRuntime`), usable from the Run tool step and agent tool calls. Input is an artifact reference in the same tenant, project and run (anything else returns the same not-found as `read_artifact`); output is one record per page with text, detected tables, page count and metadata, shaped by `ResultShaper` (large results to the artifact store), marked `untrusted:true` and character-filtered. Parsing is PdfPig 0.1.16 (Apache-2.0) behind `IPdfTextExtractor`, only in the adapter `AgentPlatform.AgentRunner.Pdf.PdfPig`, and runs in a separate worker process (`AgentPlatform.AgentRunner.Pdf.Worker`) with size, page, time and memory caps (Windows Job object; on Linux a container memory limit is required). Scanned PDFs return `NEEDS_OCR`. Table detection is a heuristic tuned on the three lab invoice layouts (line table with header found on all of them). Known limits: no OCR; a one-row table can merge with a totals line just below it; `--dev-read-document` is the only way to try a PDF until email intake attaches files to runs.
- **AP demo lab, phase 1 (since `951687ff`):** development-only simulated systems under `demo-lab/` (own solution, outside the platform), started with `scripts/demo-lab-up.ps1` (`docker-compose.demo-lab.yml`, profile `demo-lab`, all on 127.0.0.1): ERP database `DemoLabErp` on the local SQL instance (40 vendors, 150 POs, receipts, past invoices; read-only login `demolab_reader`), a read-only mock ERP API on 6610 (API key, `/openapi.json`), a supplier portal on 6620, smtp4dev (SMTP 6625, IMAP 6626, UI 6627, inbox `ap-invoices@demo.local`), and an invoice generator (3 layouts, 6 case types, `manifest.json` answer key) with `send-invoices`, `portal-drop`, `reset`, `smoke` and `down` scripts. Phase 2a (since `00386806`) adds seven more case types (partial delivery, tax error, rounding, credit note, foreign currency, multi-page, scanned; 13 in all, with reason codes in the manifest; quantity exceptions use one code, `QTY_EXCEEDS_RECEIVED`), paced sends (`-PerMinute`, up to 1,000), an approved-payments sink `ap.ApprovedPayments` with an insert-only login `demolab_payments_writer` (granted the table only) and REST reads on the ERP API, a notifications mailbox `ap-notifications@demo.local`, and `scripts/demo-lab-score.ps1` with a documented run-outcome format (`demo-lab/scoring/OUTCOME-FORMAT.md`). Not wired to the platform yet: the bootstrap, the governed payments tool, the reference workflow and metrics follow. See `demo-lab/README.md` and `demo-lab/THREAT-NOTE.md`.
- **Pagination (since `158478c2`):** one shared Pager (`frontend/console/src/shared/ui/Pager.tsx`: 25/50/100, "Showing 1–25 of N", state in the URL, reset to page 1 on filter change); `LoadMoreBar` gives the run list the same look. Paged in the data query (default 25, cap 100, stable order, access and membership filtering before the count, response `{ items, totalCount, page, pageSize }`): `GET /api/v1/approvals` (`limit` ignored), `/admin/users` (500 cap removed), `/assets` (optional `sharedOnly`), `/projects/{id}/members`, `/agents`, `/tools`; those six grids request one server page at a time. Small lists page client-side. Known limits: the add-member picker excludes only the current page's members; Studio pickers still use unpaged list calls; grid sort, filter and hide columns are parked (owner: no grid library).
- **Run tool step (since `cc6d847c`):** node type `tool.run` ("Run tool", action) runs one pinned, Published tool version directly with no model, through the agent tool-call path (`PinnedToolBinding`, definition runtime): availability, `CONNECTION_CHANGED`, fixed parameters that arguments can't override, the 1,000-record cap with `truncated`, artifact hand-off. Output envelope {summary, sample, artifactRef, truncated, rowCount}. Promotion checks the pin (`TOOL_VERSION_NOT_PUBLISHED`, `TOOL_ARCHIVED`, `OPERATION_NOT_AVAILABLE`, `CONNECTION_*`, `TOOL_PIN_INVALID`, `MAX_RECORDS_INVALID`). Studio: Published-only picker with newer-version notice, argument fields from the tool schema, Max records 1–1,000, step details with Download full result.
  - Known limits: not allowed in sub-workflows; Max records only for definition-backed tools; a legacy non-GET HttpApi tool is never auto-retried and its output over 64 KiB fails; `RATE_LIMITED` retries per the node's retry settings (owner default); draft save doesn't check the pin, promotion does.
- **Connector framework (since `36206dfd`, migrations 0045 and 0047):** tenant-level connector definitions as versioned data (ADR 0001) with maker-checker publish; connections with revisions activated by a second person; OpenAPI 3, Postman v2.1 and manifest import (request body only, 2 MiB, budgets; GET and HEAD only, others listed as skipped); definition-backed tools with frozen fixed parameters; the HTTP definition engine (origin-pinned, no redirects or decompression, byte cap, per-tenant breaker and rate limit); results capped at 1,000 records with `truncated`, above 50 rows or 64 KiB a summary plus an artifact; the encrypted artifact store (Local or S3, per-artifact AES-256-GCM, quotas, tenant retention purge, download audited, same 404 when unreachable); `read_artifact`; Test connection as a Runner job (reachability); internal operations (`IsInternal`) never listed or directly pickable.
  - Endpoints: `/api/v1/connector-definitions`, `/api/v1/connections`, `/api/v1/artifacts/{id}` (and `/content`, `settings`). Permissions `connectors.manage`, `connectors.publish` (Admin), `artifacts.download` (Admin, Project Owner, Author). Deny-only roles `platform_api_restrictions` and `runner_restrictions` (logins to be added at deployment).
  - Configuration: `Artifacts:Backend` (unset = off), `Artifacts:Encryption:*` (outside Development the key ring comes from the vault, `artifacts/kek-ring`, and S3 static keys from `artifacts/s3-*`; the same settings in configuration are refused), `Connectors:AllowedPorts`, `AgentToolkit:AllowedHosts`; see `docs/connectors/artifact-store.md`. Threat model: `docs/architecture/threat-models/connector-framework.md` (C1–C52).
  - Known limits (owner decisions E1–E6): HttpApi connectors send a Broker-leased credential; platform secrets move to the vault (`build-vault-secrets`); only the HTTP engine exists; no `artifactRef` on `transform`; connections are used through tools in Agent steps until the Run tool step lands; the simpler one-flow wizard comes in `build-connection-wizard`.
- **Workflow names unique per project (since `4abd9823`, migration 0046):** `UQ_WorkflowDefinitions_ProjectName` on (TenantId, ProjectId, Name) and `UQ_WorkflowDefinitions_NoProjectName` on (TenantId, Name) where ProjectId IS NULL, both for not-deleted rows; the tenant-wide name index is gone. The same workflow name can exist in different projects; project names stay unique per tenant. Create and rename collisions return 409 `name_not_available` ("That name isn't available here"). Nothing resolves a workflow by name (audited); everything is by id.
  - `projectName` added to `GET /workflows`, `/workflows/{id}`, `/workflows/release-overview`, `/approvals`, `/approvals/{taskId}` and `/agents/{id}/usage`, released only for projects the caller can reach. The Console shows the project beside workflow names in cross-project views (Runs, Approvals, Environments, Studio toolbar, agent usage).
  - Known limits: one project-name query per distinct project (batch lookup is a follow-up); EF logs duplicate-key text on a collision (server logs only).
- **Console navigation and Studio dock (since `613ac8a1`):** Execution = Runs, Approvals; Configure = Projects, Users, Personas, Models. Queues is a tab of Runs (`/runs?tab=queues`, project scope and "All projects" kept). Project assets live in Projects > Assets; a "Shared" entry at the top of Projects (`/projects/shared`) holds tenant-wide assets and queues. `/queues` and `/assets` redirect with the scope kept. The Runs route is open to any signed-in user; the Runs tab needs `runs.view` (owner: the Runs nav item keeps needing `runs.view` for now).
  - Workflow Studio: one full-height right dock with Properties and Assistant tabs, optional split, resizable (320–720 px), collapsible to an icon strip, layout remembered per user in the browser, a slide-over drawer under 1024 px; no floating windows.
  - Known limits: shared assets are filtered client-side; the dock drawer has no focus trap; dock resize uses mouse events (touch gets the drawer).
- **Connector operations catalog (since `5bc8b596`, migration 0044):** `connectors.ConnectorRegistry` has `EngineType`, `Source` (Builtin, Migration, Definition) and a nullable `TenantId` (NULL = platform built-in). `connectors.ConnectorOperations` holds each operation: key, category, description, input and output JSON Schema, side effect (Read or Write), risk, status (Available or Planned), `SchemaVersion`, `Source`. `agents.ToolVersions.ConnectorOperationKey` (NULL on HttpApi = `request`).
  - Rows: the migration seeds the Planned connectors Browser Automation (34 operations: 22 Read, 12 Write) and Slack (2). Mainframe 3270 dropped (owner). HttpApi registers itself at Runner start from the embedded manifest `AgentToolkit.Infrastructure/Manifests/HttpApi.connector.json` (idempotent, never deletes). No API writes the catalog. Old Mainframe rows in existing dev databases are kept (owner).
  - Endpoints (user principal, `agents.view`, GET only): `GET /api/v1/connectors`, `GET /api/v1/connectors/{type}/operations?category=&status=&search=`, `GET /api/v1/node-types`.
  - Refusal: anything but an Available operation is refused with `CONNECTOR_NOT_AVAILABLE` / `OPERATION_NOT_AVAILABLE` at tool draft save and publish, agent save and publish, promotion and run. Today only HttpApi `request` has a runtime (`ConnectorOperationRule.HasRuntime`, used by the executor, the harness tool path, `PinnedToolBinding` and promotion).
  - Studio: the Toolkit Action node is connector, then operation, then that operation's fields; Planned entries are disabled. Node type descriptors come from one server source (`AgentRunner.Application/NodeTypes/NodeTypeDescriptorCatalog.cs`, 15 types, including `tool.run` and `data.transform`), and Studio matches them exactly (parity test, no allow-list); fork, join, for-each and call-workflow are control nodes; new nodes save their required defaults.
  - Console: Agent Hub Connectors and Node types tabs are tables with category chips, search, status filter and a Schema or Details drawer; the same reference opens from the Studio palette. Side effect is not shown as a column: Write operations and tools show "Changes data", and publishing a writing tool explains the second-person rule.
  - Known limits: the shared `app_role` can still write the catalog (enforced by code; a dedicated Runner role is a deployment follow-up); undeclared Builtin operations are logged, not retired; the Tools list badge reads each tool (add the side effect to the list response).
- **Telemetry (OpenTelemetry, since `348a2117`):** all three hosts export traces and metrics through one adapter, `AgentPlatform.Observability.OpenTelemetry` (`AddPlatformTelemetry` in each Program.cs). Component code uses only the platform seams (`ILlmSpanEmitter`, `ILlmCallTelemetryPublisher`) and System.Diagnostics; replacing the SDK means replacing the adapter (architecture test).
  - Config: `Observability:Exporter` = Otlp | File | Null; `Observability:Otlp:{Endpoint,Protocol,Headers,SamplingRatio,ExportMetrics,ServiceName,AllowInsecureEndpoint}`; `Observability:CaptureContent` (off); `Observability:Propagation:TraceContextHosts`. No endpoint means nothing is exported. Local viewers: `docker compose --profile telemetry up -d otel-dashboard` (Aspire, UI on 18888) or `--profile telemetry-jaeger`; Arize Phoenix and AX examples in `docs/local-development.md`.
  - One run is one trace (traceparent carried in the orchestration input); spans for run, node, tool.call and chat; trigger fires and SLA sweeps are roots; public requests are re-rooted with a link; `/internal/v1` continues a parent only for service tokens; traceparent only, never baggage or tracestate.
  - LLM spans: OpenInference plus `gen_ai.*`, with tenant, project, user, run, node and cost; prompts and responses off by default, redacted when on. Metrics: `agentplatform.llm.tokens`, `.llm.cost`, `.llm.duration`, `.run.count`, `.run.duration`, `.approval.wait` (bounded labels, never run ids).
  - Logs: NLog files carry `trace=` and `span=` ids; logs are not exported over OTLP yet (owner: later). HttpClient log lines below Warning are not written; header values are redacted.
  - Provider keys: rolling key-encryption-key rotation (with a vault, rotate the `llm/provider-kek-ring` secret, no restart; see `docs/secrets.md`; `KeyEncryptionKeys` + `ActiveKeyEncryptionKeyId`, or the single `KeyEncryptionKey` shorthand; CLI `--provider-key-kek-counts` and `--rotate-provider-keys [--max-rows=N]` on the Platform API); Vault replace without Vault is refused (409); old Vault paths deleted only under a configured prefix; a missing or undecryptable key is an error, never a fallback; "require project keys" refuses key-free providers anywhere in the chain; composite tenant and project foreign keys (migration 0043).
  - Known limits: traceparent goes to every outbound host unless `TraceContextHosts` is set; the Credential Broker does not re-root inbound trace context; error spans are kept per span (whole-trace retention needs collector tail sampling); the File exporter writes only LLM and run-start records.
- **Agent Hub (since `87b0971`, `build-library-console`):** Build > Agent Hub at `/agent-hub`, tabs Agents, Tools, Connectors and Node types (gated on `agents.view`); since `8504d6ce` there are five, in this order: Agents, Templates, Tools, Connectors, Node types.
  - Agent and tool editors with version history, diff and If-Match publish (409, 428 and maker-checker messages). Tool publish is unchanged: `tools.publish`, a second person.
  - Where used: `GET /api/v1/agents/{id}/usage` (workflow versions pinning the agent; unreachable projects omitted; 500-row cap after project filtering, `truncated` flag shown as "This list may be incomplete") and `GET /api/v1/tools/{id}/usage` (agent versions pinning the tool).
  - Tool archive: `POST /api/v1/tools/{id}/archive` and `/unarchive`, and `GET /api/v1/tools?includeArchived=true`, all need `tools.archive`, Admin only (migration 0042). Project names are withheld from non-members.
  - Studio agent picker shows a newer-version notice with a Switch button (the pin never moves by itself); the caps block reads `GET /api/v1/agents/settings` only for tenant administrators.
  - Known limits: Connectors tab shows the connector registry's coarse capability tags only, and only `HttpApi` has a runtime (Browser Automation, Mainframe 3270 and Slack are dev-seed rows); Node types come from the Studio registry and are read-only; tools have no owner column (`build-agent-sharing`); archive is audited in logs only. Follow-up: `build-connector-operations-catalog`.
- **Project access follows membership (since `55284b5`):** a user can view, run, author or chat in a project only as a member (`projects.ProjectMembers`) or as a tenant Admin (`personas.manage`). One check, `IProjectAccessPolicy`/`SqlProjectAccessPolicy` (ProjectsService), is used by the Gateway, the Registry (`ProjectAccessFilter`) and the Approvals API (`IApprovalProjectAccess`). Lists are filtered server-side; an item in a project you cannot reach returns the same 404 as a missing one. Resources with no project are unchanged.
  - Creating a project makes the creator its Project Owner member. Update, archive, restore and membership writes need `projects.manage` plus Admin or owner of that project. Member personas: Project Owner, Author, Approver, Viewer.
  - Routes: `GET /api/v1/admin/users` (Admin only; the only route returning email), `GET /api/v1/admin/personas/holders`, `POST /api/v1/projects/{id}/restore`, `GET /api/v1/projects?status=archived`. Revoking the last Admin returns 409 `LastAdmin`.
  - Migration 0039 backfills membership (highest tenant persona, never Project Owner); DevSeed/0005 covers seeded projects.
  - Console: Users page (Configure, Admin only), persona assignment by name, persona holders, project Members tab, archived projects with restore.
  - Since `0e2b03a6` (membership hardening): removing or demoting the last Project Owner returns 409 `last_project_owner` (race-safe, Admins included); membership-filtered lists bind one JSON parameter (OPENJSON), so users in thousands of projects work, and the 1,000-project usage cap is gone; approval notifications reach only members of the run's project and tenant Admins (a failed project lookup notifies nobody); the Approvals Admin check is `personas.manage` (role-name options removed); chat sessions take their project from the workflow; the member list returns display names (no email); project and workflow name clashes return 409 `name_not_available`.
  - Known limits: agents and tools are not scope-gated yet (`build-agent-sharing`); workflow names are unique per tenant until `build-workflow-names-per-project`; SLA escalations record Admins but notify the assignees (fix in `build-approval-routing`).
- **LLM provider settings (since `6c77e95`, migration 0037, spec §9):**
  - Routing lives in `llm.Routes` and `llm.RouteChainEntries`: per tenant, a logical alias or complexity hint maps to an ordered fallback chain of (provider, model id, context window, prices per 1K input and output tokens, enabled). `IModelRoutingPolicy` reads it through a 30 s cache; a tenant with no rows falls back to appsettings `LlmRouting:*`. The dev tenant is seeded by `DevSeed/0004` (classification and the `standard` and `high-accuracy` aliases on Anthropic, `default` on the fake provider).
  - Provider API keys per (tenant, project, provider), with an optional tenant default, in `llm.ProjectProviderKeys` and `llm.TenantProviderKeys` (metadata only). Secrets are in Vault, or AES-256-GCM ciphertext bound to their scope with the key-encryption key `LlmGateway:ProviderKeys:KeyEncryptionKey` (Development) or, when `Secrets:Provider` is set, the vault key ring `llm/provider-kek-ring` (mandatory then; the key from configuration is refused outside Development); with neither, keys cannot be set. Write-only: only "set", the last 4 characters and the date are shown. Per call: project key, then tenant default (skipped when `llm.TenantSettings.RequireProjectKeys` is on), else `ProviderKeyMissing`. Applied per request. The old platform-wide key (`LlmProviderKeys:*`) is retired (owner, 2026-11-12).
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
  - `/api/v1/agents`: list, get and get version need `agents.view`. Create, save draft and archive need `agents.manage`. `POST versions/{id}/publish` needs `agents.publish`. `PATCH /api/v1/agents/{id}` (`agents.manage`, audit `catalog.agent.updated`) renames an agent and edits its description with the id unchanged (project-unreachable 404, archived 409; agent names are not unique).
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

### Agent contracts (since `1ff1d8ac`; chunk `build-agent-contracts`, ADR 0002)
- **What now works:**
  - An agent version may declare an **input** and an **output** JSON Schema. Both are optional; no schema keeps the old `{ text }` behaviour. Schemas are validated at save and at publish and are immutable once published (the publish-time snapshot).
  - **Envelope:** an agent with an output schema returns `{ status, result, confidence, ... , artifacts }`; `result` must match the output schema. The model delivers it through a reserved `submit_result` tool (Anthropic and OpenAI adapters); an invalid submission gets **one repair attempt**, then the run fails. Text instead of a result is refused.
  - **Typed input:** `agent.invoke` takes `InputBindings` (per-field bindings to upstream node outputs), checked against the input schema; invalid input fails as Validation with zero model calls.
  - **`data.transform` ("Map Data")**: new node type, a deterministic mapping with an output schema, no I/O and no model.
  - **Promotion gate `AGENT_INPUT_MISMATCH`:** a binding whose type cannot satisfy the agent's input schema blocks promotion; the issue carries the node and a new `field`. Related codes: `TRANSFORM_MAPPING_INVALID`, `BINDING_NODE_NOT_UPSTREAM`, `TRANSFORM_OUTPUT_SCHEMA_INVALID`.
  - **Studio:** typed field pickers for agent input, type-mismatch warnings, a "needs_review is not handled" warning (cleared by a Decision on `output.status`), Map Data node. **Agent Hub:** input and output schema editors, Version contract view and a schema diff in Compare versions. Help pages updated.
- **Endpoints and fields touched:** agent draft save (`PUT` on the agent draft) accepts `InputSchemaJson` and `OutputSchemaJson`; an invalid, unsupported, hostile or secret-looking schema returns 400 `AGENT_SCHEMA_INVALID`. Version reads return both fields. Promotion issues gain `field`. No new route, no new permission.
- **Tables and columns:** `agents.AgentVersions` gains `InputSchemaJson` and `OutputSchemaJson` (NVARCHAR(MAX) NULL, ISJSON, 200,000 characters at most) in migration **`0049_Agents_ContractSchemas.sql`**. The last migration number is now 0049 on this branch. 0048 is expected to be the connector-credentials chunk's; renaming at merge is a file rename only. The Published-immutable trigger now also freezes both columns.
- **New project:** `src/AgentContracts/AgentPlatform.AgentContracts.Domain`, a BCL-only JSON Schema validator (no package). Supported keyword subset only; unsupported keywords are refused at save. `pattern` uses the non-backtracking regex engine, `$` is rewritten to `\z`. Hostile-schema limits: document size, depth 128, subschema and pattern caps, and a total application budget per validation (fail closed with one "too expensive to check" error).
- **Security:** threat note `docs/architecture/threat-models/agent-contracts.md`; findings S1 to S9 (S8 open as a policy question).
- **Known limits:**
  - No save-time cost estimate for recursive schemas; the run-time work budget is the control.
  - `data.transform` is not usable inside sub-workflows.
  - `submit_result` counts toward the tool-call caps, so a `MaxToolCallsPerNode` of 1 leaves no room to submit.
  - A schema-only publish needs no second person (owner policy question S8).
  - `needs_review` is not routed automatically (the author adds a Decision); human-in-the-loop behaviour is unchanged.
  - Security-sensitive actions still need audit records when `build-platform-audit` exists (threat note section 6).

### Starter agent templates (phase 1, since `8504d6ce`, chunk build-starter-agents)
ADR 0002. Phase 1 is the templates, the use flow and the Console tab; example workflows and tool generation are not in it.
- **What now works:**
  - **Templates are embedded, versioned JSON** under `src/AgentCatalog/AgentPlatform.AgentCatalog.Application/Templates/Definitions/*.template.json`, read by `AgentTemplateLoader`. Six ship; four are **Available**: `document-extractor` (tool `read_document`; needs the Documents engine), `validator` (the AP lab's nine reason codes), `classifier-router` and `summarizer-reporter`. Two are **Planned**: `data-fetcher` (engines Relational, Files) and `web-navigator` (engine Browser).
  - **Status is derived, never stored:** a template is Available only when every engine it requires is registered (the Runner-written engine catalog); a template with no instructions or no schemas is Planned whatever engines exist.
  - **Use copies a template into the caller's tenant as a Draft agent** through the normal agent and tool writers, so every content rule, limit and permission applies as for a hand-made agent. It never publishes; maker-checker is unchanged (agents.publish for the agent, tools.publish for a tool).
  - **Tools:** a template tool is generic (no connection, no credential). An existing tenant tool for the same connector operation is reused, never duplicated; otherwise a tenant-level draft tool is created. A created `read_document` tool is a draft that must be published (second person where the tool rules require it) and then added to the agent draft, because an agent draft can only pin Published tool versions. The result and its next steps say so.
  - **Provenance** is the agent description ("Created from template <id> version <n>."). Tenant, owner, author and project come from the validated caller, never from the request; a project the caller cannot reach answers the same 404 as a missing one.
  - **Console:** Agent Hub **Templates** tab (`/agent-hub?tab=templates`, second tab after Agents), cards with a preview, a Use template dialog (name, project, model alias, limits) and the Draft result with next steps. Five help pages: Start from a template, and one each for Document Extractor, Validator, Classifier/Router and Summarizer/Reporter.
- **Endpoints** (`AgentTemplatesController`, user principals only):
  - `GET /api/v1/agent-templates` (`agents.view`): the templates with status, required and missing engines, tool names and input/output summaries.
  - `GET /api/v1/agent-templates/{id}` (`agents.view`): one template in full (instructions, schemas, limits, suggested alias, tools). 404 for an unknown id.
  - `POST /api/v1/agent-templates/{id}/use` (`agents.manage`; `tools.manage` is also needed to create the tool, without it the tool is reported as not created and the agent draft is still made): 201 with the agent id, draft version id, tool outcomes (Created, Reused, NotCreated) and next steps; 400 invalid override; 403 missing permission; 404 unknown template or unreachable project; 409 Planned template (names the missing engines).
- **Tables and migration:** none, no migration. 
- **Security:** threat note `docs/architecture/threat-models/starter-agents.md`; S1 and S2 are fixed and pending a re-check by the Security Engineer.
- **Known limits:**
  - Data Fetcher and Web Navigator are Planned, and the engine ids Relational, Files and Browser are provisional until those engine chunks land (check the ids then).
  - No example workflows, no "generate tools from a connection", no tenant-to-tenant or environment migration of a template copy.
  - The classifier cannot constrain `category` to the supplied ids by schema, so a workflow must route an unknown category to review.
  - Schema `maxLength` bounds are a follow-up (they also change the AP fixtures and lab expectations).
  - The alias picker lists aliases only for tenant Admins; other users type the alias.
  - Audit actions are not wired (they wait for `build-platform-audit`; see the implementation log follow-ups).

### Relational engine (since `25ec83f2`, chunk `build-data-engine-relational`)
- **What works:**
  - Engine id exactly `Relational`: a read-only SQL Server engine for approved queries, read-table, describe schema and introspection, dispatched by the Runner (`DefinitionToolRuntime`, `PinnedToolBinding`).
  - A strict allow-list validator accepts one SELECT only (no writes, execution, comments, `SELECT *`, system catalogs, other databases, linked servers; delimited names must be ASCII with no leading or trailing space). Every call also runs in an always-rolled-back transaction.
  - Bound, typed parameters; a 1,000-record cap with `truncated`; byte, cell, time and concurrency caps; large results go to the artifact store; sensitive columns are redacted; every database error maps to a fixed code with no database text.
  - Test connection warns when the login can write. Introspection reads metadata only and stores a proposal for review (never published automatically).
  - Usage records are written as structured log events (ids, counts and codes only).
  - Help page `Connect a database / approved queries`.
- **Tables:** `connectors.RelationalConnectionDetails` and `connectors.RelationalIntrospectionJobs` (plus reference tables `ref.RelationalEncryptModeCodes` and `ref.RelationalJobStatusCodes`), migration `0052_Connectors_RelationalConnectionDetails.sql`.
- **Tests:** RelationalEngine 656, AgentToolkit 313, AgentCatalog 446. The live tests and the demo-lab proof (throwaway `DemoLabErpTest_Rel`) run on `.\SRI`; `AGENTPLATFORM_REQUIRE_LIVE=1` turns their skips into failures.
- **Known limits:**
  - SQL Server only.
  - Integrated security is Development-only; the Broker-delivered SQL login, Relational authoring, the connection-details API and security conditions S1 to S3 come with `build-connection-wizard`.
  - The TCP/TLS live path is unverified (the Development instance has TCP disabled; the local path is shared memory).
  - No connection wizard in the Console.
  - No Platform API save or publish path for Relational manifests yet (definitions are authored by import).
  - No API to author connection details.
  - R45 (search `dt.History` for the login) is deferred to `build-connector-credentials`: integrated security has no secret.
  - R46 is covered by an Activity test only (the engine starts no span of its own and SqlClient 5.2 emits none); a test with the real OpenTelemetry exporter is not built because the test project may not reference OpenTelemetry.
  - R48 is half done: the manifest `sensitive` flag is carried on `RelationalParameterDeclaration`, but no step-details masker uses it yet (the engine never logs parameter values).
  - R22 (query cost guard) is not built.
  - The catalog lists the `Relational` operations as Available although no Console path can create a connection yet.

### Browser engine (since `e20a9ce7`, chunk `build-browser-engine`)
- **What works:**
  - Engine id exactly `Browser` (connector `BrowserAutomation`): Playwright for .NET driving a pinned Chromium inside the Agent Runner, one browser process and one fresh random profile per session, reached only through a per-session egress proxy (loopback blocked, every host on both the connection's and the operator's lists, one DNS answer validated). Dispatched by the Runner (`DefinitionToolRuntime`, `PinnedToolBinding`) as ONE command per tool call, never in orchestration code.
  - **24 of the 34 operations are Available** (open, navigate, go back and forward, refresh, close tab, get page URL, handle dialog, upload file, wait for page load, click, type into, set text, hover, set checked, select item, send hotkey, scroll, get text, get attribute, extract table, element exists, wait for element, take screenshot); the other 10 stay Planned (`ConnectorOperationRule.HasRuntime`). A Runner only registers them when the engine flag is on and the version-locked browsers are installed.
  - **Engine flag:** `BrowserEngine:Enabled`, false by default everywhere (Development script `dev-services-up` sets it when Chromium is installed). Debug output variables of the driver are stripped and, when set at start, refuse registration. The browser process gets an allow-listed environment only (profile folder for HOME and temp).
  - **Secure text:** `type_into` with a fixed `secureTextRef` leases the credential from the Broker for the run's tenant only, checks the page at the moment of typing (https or test http, host on the connection's start host, same-origin frames judged by the browser-reported frame URL, field kind), writes the REQUIRED audit before typing, fills the same element handle, checks the field landed, revokes the lease on every path. The value is never in an argument, output, log, audit row, trace or screenshot (masked); trace stops before the first secure typing.
  - **Session control:** a session is bound to tenant, project, run, connection AND the connection revision (a new active revision closes it and refuses the step `CONNECTION_CHANGED`); capacity limits give `BROWSER_BUSY` (the only retryable code); idle, lifetime, run end, node end, cancel and shutdown close the browser; leftover profile folders named like the engine's own are purged at start.
  - **Evidence:** failure screenshot (default on), per-step screenshot and trace (off) from the connection revision, downloads (off) and uploads from this run's artifacts, all stored in the run's artifact scope; the 16 MiB download cap is enforced while the file downloads. The Console's run step shows screenshots and a trace link (`traceRef`); traces are Admin-only to download.
  - Help page `Browser automation`; Agent Hub tool editor can pin a Browser connection; Studio simulation notes.
- **Migrations:** `0056_Connectors_BrowserEngineOwnership.sql` (the 34 operation rows and the registry row become `Builtin`, owned by the runtime registrar), `0057_Agents_BrowserToolBinding.sql` (a third `CK_ToolVersions_DefinitionBinding` shape for a browser tool), `0058_Artifacts_EvidenceContentTypes.sql` (artifact content types: json, png, jpeg, zip, octet-stream).
- **Endpoints and tables touched:** no new route. `GET /api/v1/artifacts/{id}/content` now serves binary evidence (Admin only for traces; screenshots and files by project access). Tables: `connectors.ConnectorOperations` and `connectors.ConnectorRegistry` (Source and Status written by the Runner at start), `agents.ToolVersions` (check shape), `artifacts.Artifacts` (`ContentType`), `audit.AuditEvents` (seven `browser.*` event types, written by `RunnerBrowserAudit`).
- **Tests:** BrowserEngine suite (unit, runtime and live over a real Chromium and a local test site; `AGENTPLATFORM_REQUIRE_LIVE=1` turns a missing browser into a failure), AgentRunner dispatch, audit, sink, replay and catalog-registration tests, Artifacts content types and purge.
- **Known limits:**
  - Open security follow-up N5 (frame-origin race in the secure-text check: a sandboxed frame on an allowed host looping `history.pushState` can occasionally be matched as the allowed origin, 2 hits in about 11,400 reads; `PlaywrightBrowserSession.Secure.cs`), accepted by the owner on 2026-11-19; see threat model R8.
  - Saved login state (storage state, cookies reuse) is deferred.
  - The secure-text host gate is the interim one: only the connection revision's own start host. It becomes the credential scope's allowed-hosts list when `build-connection-wizard` lands (one adapter over `ISecureTextHostGate`).
  - Chromium only (no Edge, Firefox or attach to a running browser).
  - Single-worker session affinity: a session lives in one Runner process; if that worker restarts the session is lost (`BROWSER_SESSION_LOST`), never reopened.
  - The Web Navigator starter template stays Planned (a shell with no instructions or schemas) even when the engine is registered.
  - The Linux seccomp profile and the engine flag in the Kubernetes base are infrastructure follow-ups (DevOps), not in this branch.
  - The one 24-operation catalog state exists only in a database where a Runner with the engine has started; a fresh database shows all 34 Planned.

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
- **Credential Broker:** the in-memory secret backend runs only in Development. With `Secrets:Provider` set, the Broker uses the vault adapters on a separate path (`Secrets:Broker:<provider>`): HashiCorp issues and revokes dynamic leases, Azure and Conjur hold each credential as `credentials/<tenant>/<target>/<scope>` (tenant-bound since `feat/connector-credentials`; an old `credentials/<target>/<scope>` secret is no longer read). Revoke accepts only a lease id under the Broker's own role path. Outside Development it refuses to start when its prefix equals the platform prefix, so production needs `Secrets:Broker:<provider>:PathPrefix`. **Since `03c9da80`:** every route is authenticated and authorized (below); on `master` its routes still authenticate no caller and keep no lease table (escalation E1).
- **Toolkit:** only the HTTP connector is real (`build-connector-expansion`, which needs an owner decision). Since `03c9da80` the HttpApi engine places a leased credential (header, query, basic, bearer), refuses `database-login` and OAuth placements (`PLACEMENT_NOT_SUPPORTED`), scrubs leased values of 6 or more characters from records and errors, and refuses a fixed parameter on the credential's own name (N1).
- **Runtime:** records sessions.
- **LLM Gateway:** writes `observability.CostLedger`.

### Secrets (since `build-vault-secrets`; merged `19484d52`)
- **Projects:** `src/Secrets/AgentPlatform.Secrets.{Domain,Application,Infrastructure}` (the port `IPlatformSecretProvider`, key rings, `ProductionSecretGuard`, `VaultConfigOverlay`, DI) and four adapters: `...Adapters.HashiCorpVault` (KV v2; Kubernetes, AppRole or dev Token auth; dynamic leases for the Broker), `...Adapters.AzureKeyVault` (workload identity or managed identity), `...Adapters.CyberArkConjur` (REST, JWT or dev API key) and `...Adapters.Development` (user secrets). Tests: `tests/AgentPlatform.Secrets.Tests`. Design: ADR 0003 (`docs/architecture/decisions/0003-vault-secrets.md`); operator guide: `docs/secrets.md`; threat model: `docs/architecture/threat-model-vault-secrets.md`.
- **What works:** every platform secret comes through one port. Consumers: the artifact key ring (`artifacts/kek-ring`) and optional S3 keys, the LLM provider key ring (`llm/provider-kek-ring`), the Runner service private key and the Platform API public key (`service-auth/*`), the user token signing key, OTLP headers, per-host connection strings, and the Broker's credentials. Key rings rotate in place within `Secrets:RefreshInterval` (no restart); the last good value is served for `Secrets:MaxStaleness`. Every rotatable key secret holds TWO keys (primary and secondary, with a `generation`, optional `createdAt` and `retired` list): the artifact and LLM key rings, the user token key (`auth/user-token-signing-key`) and the Runner key pair (private key set for the Runner, public key set for the Platform API). The Platform API accepts a token from either listed key and swaps its key sets in place (no restart), following the three-step rotation procedure in `docs/secrets.md`. A refreshed key set that drops a key still needed, changes the active key without a higher generation, or changes a key's material is REFUSED: the host keeps the last good set, logs a warning without ids or paths, and reports `RefusedRefresh`. Other overlaid values (connection strings, OTLP headers, S3 keys) are read once and need a restart to change. Adapters never follow redirects, cap bodies at 1 MiB and refuse non-https addresses (loopback http only for the dev container). Secret types print as redacted; no secret value, key id or logical name is logged or put in telemetry.
- **Production rules:** outside Development a provider is mandatory, and the host refuses to start when a secret arrives through configuration or the environment (`ProductionSecretGuard`: named keys, suffix heuristics, `Password=` in connection strings, PEM blocks). Static vault tokens, the Development adapter, the in-memory Broker and Runner key generation are refused. Development with no `Secrets:Provider` keeps every legacy setting working as before.
- **Config keys:** `Secrets:Provider` (`HashiCorp`, `AzureKeyVault`, `CyberArkConjur`, `Development`), `Secrets:RefreshInterval`, `Secrets:MaxStaleness`, `Secrets:RequestTimeout`, `Secrets:Rotation:MaxAgeDays` (default 90; a key whose ring records `createdAt` and is older is `RotationNeeded`), sections `Secrets:HashiCorp`, `Secrets:AzureKeyVault`, `Secrets:CyberArkConjur`, `Secrets:Development`, and Broker overrides `Secrets:Broker:<provider>`. Details in `docs/secrets.md`.
- **Surface:** one Admin-only user route, `GET /api/v1/admin/secret-health` (`personas.manage`, user principals only; returns `{ items: [{ name, state, reason }] }`, state `Ok | RotationNeeded | RefusedRefresh`, names and fixed strings only; this host's secrets, the Runner's are not listed). No tables and no migration of its own. A dev vault container is optional (`scripts/dev-services-up` `-Vault`; see `docs/local-development.md`).
- **Limits:**
  - The LLM provider key ring is mandatory when a provider is configured: any host composing the LLM Gateway (Platform API, Runner) fails to start without `llm/provider-kek-ring`. The artifact key ring is likewise required where the artifact store has a backend.
  - The Broker in production needs `Secrets:Broker:<provider>:PathPrefix` different from the platform prefix; its Vault identity must be limited to its own prefix and the lease mount. The application cannot tell the three hosts apart at the vault: separation depends on one vault identity and policy per host (`docs/secrets.md`, "Vault identities and policies").
  - Broker revoke is hardened (HashiCorp accepts only `<LeaseMount>/creds/<role>/<id>` and uses the path form of `sys/leases/revoke`), and E1 is closed since `03c9da80`: Broker routes authenticate the caller and every issued credential is recorded in `security.CredentialLeases`.
  - Azure Key Vault and Conjur are tested only against in-process fakes, never a real vault.
  - Closed in revision 2: VS-08 (refused refresh and status flag) and VS-15 (two keys, no-restart rotation). Deferred security findings: VS-10 (one environment name switches every relaxation; deployment manifests must pin it), VS-11 (Broker lease role naming and TTL; closed since `03c9da80`, except the vault role `max_ttl` check, CC-F07), VS-12 (fail-open defaults when the seam state is missing), VS-13 (HashiCorp re-login on every 403). CyberArk CCP is not supported.
  - A single plain value (the old form of the user-token key or a Runner PEM) still loads as a one-key set and is flagged `SingleKeyOnly`; it cannot be replaced silently (a replacement under the same id is refused), so migrate it to a two-key set as `docs/secrets.md` describes. A key without `createdAt` is not age-checked. The secret-health route shows the Platform API's view only; the Runner logs its own refusal warning.
  - Runner key rotation: publish the new PUBLIC key set first, then the private set; the Platform API follows without a restart.
  - Revision 3: a refreshed set is also refused when its new active id was not already listed, the active id is retired, a retired id returns, the generation jumps by more than 1000 (reasons `UnlistedActivation`, `ActiveKeyRetired`, `RetiredKeyReturned`, `GenerationOutOfRange`), or its consumer cannot load a key (the Runner issuer and the Platform API register a check with the provider; reason `InvalidRing`). `RefusedRefresh` clears when the vault is back on the accepted version or a newer valid one is accepted. Residual: secret-health is visible to every tenant's Admin (`personas.manage`); a platform-operator permission comes later.

### Audit (shared audit component, since `build-connector-credentials` part 1b
- **What it is:** one append-only, tamper-evident audit store with one writer seam (`IAuditWriter`), projects `src/Audit/AgentPlatform.Audit.{Domain,Application,Infrastructure,AspNetCore,Api,SecretsAdapter}`, tests `tests/AgentPlatform.Audit.Tests`. Design and operator guide: `docs/audit.md`; threat model: `docs/architecture/threat-model-connector-credentials.md`.
- **Used today on the credential paths only:** Credential Broker (`broker.lease.*`, `broker.probe.*`, `broker.auth.failed`), the Runner's secret delivery (`runner.connector.secret-delivered`) and platform secret reads (`secrets.*`). `build-platform-audit` moves the other components (approvals, publishing, membership) onto it.
- **Endpoint:** `GET /api/v1/audit/events` (Platform API, user principals only, service principals get 403). Permission `audit.read`, seeded to Admin. Tenant comes from the validated principal; filters category, eventType, from, to, clientId, userId, outcome, runId; newest first, `pageSize` 1 to 200, opaque `cursor`. Reading is itself audited (`audit.read`).
- **Tables (migration 0050):** `audit.AuditEvents` (hash-chained rows: caller, called side, target, outcome; no secret value, vault path, token or personal data), `audit.AuditPurgeAnchors`, and the governed procedure `audit.PurgeOldEvents` (`WITH EXECUTE AS OWNER`, run only by `audit_purge_role`, refuses a cutoff younger than 30 days, writes an anchor and its own `audit.purged` event). `app_role` has SELECT and INSERT on the events and SELECT on the anchors; UPDATE, DELETE and ALTER are denied. The legacy `security.CredentialAuditLog` is still written for run leases (dual write).
- **Behaviour:** grants fail closed (no audit row, no credential, and the backend lease is revoked); denials are still returned if the audit write fails. Authentication failures are coalesced and written off the request thread. Retention `Audit:RetentionDays` default 400, minimum 30; the purge job is off by default (`Audit:PurgeEnabled`). Each row also goes to a structured NLog file (`logs/audit-<date>.jsonl`) for a SIEM.

### Platform-wide audit (since `12b0d1e9`, chunk `build-platform-audit`)
- **What changes:** every security-sensitive Platform API route is declared `[Audited("event.type")]` (minimal APIs: `.Audited(...)`) and every other mutating route `[NotAudited("reason")]`; the audited-endpoint pipeline (`Audit.AspNetCore/EndpointAudit.cs`: capture filter, `RequestAuditMiddleware`, `IEndpointAudit`) writes one record per request, Granted or Denied/Error with a fixed reason code. About 75 event types (projects, identity, llm, secrets, artifacts, assets, runs, queues, catalog, workflows, approvals, auth, access, platform); the full list is in `docs/audit.md` section 6.
- **Every 401 and 403** is written as `access.authentication.failed` / `access.authorization.denied` with a reason (TokenMissing, TokenInvalid, TokenExpired, WrongAudience, PermissionMissing, WrongPrincipalKind, ...), coalesced and queued off the request thread (`AuditDeferredQueue`). The first request of each user token writes `access.session.first-seen`.
- **Required (fail-closed) writes:** persona assignment, project membership add and role change, LLM provider key set (tenant and project), artifact download, audit CSV export: no record, no effect (503).
- **Read API:** new filters `projectId` and `principalType`; `GET /api/v1/audit/events/export` (CSV, at most 10,000 rows, audited); tenant Admins no longer see our machine, process, service, version, internal endpoint or the token id (CC-F08).
- **Background services:** the trigger scheduler writes `workflows.trigger.fired`; the SLA sweep writes `approvals.task.escalated` (system principal).
- **Runner:** binding a secret asset into a run writes `runner.asset.secret-bound` (tenant, run, asset id) before the value is handed over; no record, no value (the run ends "Could not look up the assets").
- **Review cycle 1 hardening:** anonymous callers (refused webhooks, the development token route) never write on the request thread: their rows are queued and coalesced; a disabled development route writes nothing. Unmatched paths are recorded as `[unmatched]`, never as path text. The deferred queue has two lanes, so an anonymous flood cannot evict authenticated callers' rows or their first-seen row. A `Required` route that forgets its pre-effect write is recorded with `REQUIRED_NOT_PREWRITTEN`; a failed required write leaves a deferred `AUDIT_WRITE_FAILED` row. A body that cannot be bound is a Denied declared row (`VALIDATION_FAILED`). Only route, query, body and form parameters are harvested; the export's typed columns stay empty and its free-text filters are recorded as `invalid`. Asset rows carry the asset id. A proven webhook fire carries the trigger's tenant. The export cap is `Audit:ExportRowCap` (default 10,000).
- **Review cycle 2 hardening:** the audit secret guard also refuses LLM provider key prefixes (`sk-`, `AIza`, `gsk_`, `xai-`, `hf_`); the Runner's composition requires the secret-binding audit port, so a host without `AddRunnerAuditing` fails at start instead of handing out secret asset values unaudited.
- **Accepted limits:** a proven webhook fire is deferred on the authenticated lane and can be dropped under a flood of that lane; an authenticated caller flooding their own 401/403 rows can evict other callers' first-seen rows (the flooder stays identified). See `docs/audit.md` 6a.
- **No migration.** Not built: sign-out (a Keycloak event), a Console audit viewer.

### Credential Broker authentication, leases and probe (merged at `03c9da80`)
- **Endpoints (Broker, service principals only):** `POST /credentials` (`svc.credentials.lease`), `POST /credentials/revoke` (`svc.credentials.revoke`), `POST /credentials/probe` (`svc.credentials.probe`, a run-less lease for a credentialed Test connection, Active revisions only). Every other route and every anonymous or user call is 401; a valid token without the permission is 403; a source with too many failed authentications gets 429.
- **Tables (migrations 0049 and 0051):** `security.CredentialLeases` (one row per issued credential, written before the response; run id or connection test id, never both; no column holds the secret; after insert only `RevokedAt`, `ReapAttempts`, `NextReapAt` change). Permissions `svc.credentials.lease`, `.revoke` (0049) and `.probe` (0051) in `tenancy.ServicePermissions`, granted to `agent-runner` only. A hosted reaper revokes unrevoked leases past expiry (default sweep 1 minute, batch 100).
- **Names:** tenant-bound role `t<tenant 32 hex>_<target>_<scope>` (HashiCorp) and `credentials/<tenant>/<target>/<scope>` (static vaults); one scope-name rule (ASCII letters, digits, inner hyphens, 1 to 40). See `docs/secrets.md`, "Connector credentials (Broker)".
- **Dev helper:** `scripts/dev-seed-connector-secret.ps1`.
- **Known limits:**
  - Static vaults (Azure, Conjur, and the Development store) deliver a standing secret: revoke and expiry are bookkeeping only (CC-F06).
  - The response scrubber only removes leased values of 6 or more characters, and not transformed echoes (CC-F16).
  - There is no `jti` replay cache: a captured Broker token is replayable until expiry, at most 5 minutes (CC-F14).
  - The probe lease is granted for an Active revision, or for a Draft only on a listed host of a bound scope (allowed hosts per credential scope, below; unmerged).
  - `ServiceAccountId` is recorded in audit rows only at the Broker; other hosts do not set it yet.
  - The legacy `toolkit.http` and `notify.webhook` path still sends no credential to its target.
  - TLS between Runner and Broker is deployment configuration: the code enforces only the address guards (https, or loopback http behind a TLS-terminating proxy or sidecar). Mutual TLS or a mesh is recommended in any real network.
  - All hosts share one `app_role`, so the Platform API's login can append audit rows and set `RevokedAt` (CC-F13, deferred to per-host logins).
  - The `database-login` placement has no engine yet (a relational engine is a follow-up); the Console has no audit viewer.
  - Deferred findings: CC-F06, CC-F07, CC-F08, CC-F13 to CC-F18 (threat model section 5).

### Allowed hosts per credential scope (since `a1600ab3`, chunk `build-connection-wizard` part A1)
- **What it is:** a credential scope (tenant, target type, scope name) can carry a list of hosts its secret may be sent to. New component `src/CredentialHosts/AgentPlatform.CredentialHosts.{Domain,Application,Infrastructure}`, tests `tests/AgentPlatform.CredentialHosts.Tests`. Design and controls W1 to W14 and W23: `docs/architecture/threat-models/connection-wizard.md`.
- **Shared service:** `ICredentialHostPolicy` (Domain) decides `Allow`, `NoListLegacyAllow` or `Refuse` for a `CredentialHostQuery` (tenant, target type, scope, normalised host and port, revision state Draft or Active, purpose). It fails closed (any read error is `ListUnavailable`) and has no cache. `CredentialHostNormalizer` is the one normaliser (IDNA, IP shorthand refused, one trailing dot, default ports, one-label wildcards `*.suffix` for HttpApi and Browser only). The browser engine's secure text calls this same interface with purpose `BrowserSecureText` (a scope with no list is always refused there).
- **Rules:** a scope is *bound* once its first entry is approved and stays bound after every entry is removed (a bound scope with no entries refuses every host). A scope with no list keeps today's behaviour for **Active** revisions only (`NoListLegacyAllow`, audited as such); a **Draft** never gets a credential for it. A Draft is tested with its credential only on a listed host of a bound scope.
- **Admin routes (Platform API, user principals, never the Broker or a vault):** `GET /api/v1/credential-scopes?targetType=` (the credential picker: catalog scopes with binding state, entries and the "no allowed hosts set" warning; `connectors.manage` or `credentials.hosts.manage`), `POST /api/v1/credential-scopes/{targetType}/{scopeName}/allowed-hosts` (adds a **Pending** entry, 201), `POST /api/v1/credential-scopes/allowed-hosts/{entryId}/approve` (If-Match; a different person than the adder, else 403 `MAKER_CHECKER`), `DELETE /api/v1/credential-scopes/allowed-hosts/{entryId}` (If-Match, immediate, 204). Writes need the new permission `credentials.hosts.manage` (seeded to Admin only). An entry must be inside the platform's network list (`AgentToolkit:AllowedHosts` and `Connectors:AllowedPorts`; for Relational `RelationalEngine:AllowedServers` and `AllowedPorts`), at most 50 per scope. Every change and refusal is audited (`credentials.allowed-host.added|approved|removed`) with the Granted record written first and required.
- **Enforcement:** Credential Broker probe lease (the host comes from the revision row; Draft only on a listed host; new deny reason `HostNotAllowed`), Broker run lease (the request now carries `ConnectionId`; the Broker loads it in the token's tenant, requires the scope to match and decides on the revision's host; `HostBindingRequired` for a bound scope with no connection, `ConnectionScopeMismatch` for an unknown, foreign or mismatching one), Runner (`DefinitionToolRuntime` decides before any lease and the engine for every page; the connect callback asserts the destination equals the host the credential was bound to, before DNS).
- **Credentialed tests:** `POST /api/v1/connections/{id}/tests` accepts `{ revisionId?, kind (reachability|testRequest), method (GET|HEAD), path }`; the path is validated like a request target (`TestRequestPathRule`), refused when a query name or value looks like a secret or names the credential's parameter; limits 10 per tenant per minute, 10 per user per 10 minutes, 20 per connection per hour (429 `TEST_RATE_LIMITED`). The Runner (`ConnectionTestWorker`) refuses **every** redirect, reads at most 64 KiB, and stores only the result code, status, time, `CredentialMode` (`Used`, `NotNeeded`, `NoScope`, `HostNotAllowed`, `NoAllowedHosts`, `CredentialFailed`) and a type-skeleton `PreviewJson` (at most 512 characters, no value). Every request, refusal, lease, delivery and withheld credential is audited.
- **Tables (migration 0053):** `security.CredentialScopeHostBindings` (app role cannot update or delete), `security.CredentialScopeAllowedHosts` (adder differs from approver, 50 per scope, FK to the platform scope catalog, trigger), new `connectors.ConnectionTests` columns `Kind`, `RequestMethod`, `RequestPath` (cleared when the row completes), `CredentialMode`, `PreviewJson`, `ProposalJson`, and two rate-limit indexes. The Runner and the Broker only read the lists (`runner_restrictions` denies writes).
- **Known limits:**
  - A 403 produced by a route policy is not audited yet (the gateway-wide 401/403 rule belongs to `build-platform-audit`); the service audits every refusal it produces itself.
  - Part B (relational wiring) is not built; the Console has no allowed-hosts screen yet.

### Connection wizard, server side (since `a1600ab3`, chunk `build-connection-wizard` part A2)
- **What it is:** the Platform API and Runner side of "Add connection" (controls W15 to W21 of `docs/architecture/threat-models/connection-wizard.md`). The Console screens are the next chunk step. Migration `0054` (provisional number).
- **Engine plug-in contract:** `IConnectionTypeRegistration` (`src/AgentCatalog/.../Connectors/Wizard/ConnectionTypes.cs`): an engine registers a descriptor (type key, display name, group Databases / Files and storage / Services, icon key, Details form schema, Test behaviour, Discover options) and builds the manifest from the user's Discover choices. `GET /api/v1/connection-types` lists the nine fixed cards (SQL Server, PostgreSQL, Oracle, MongoDB, Amazon S3, Azure Blob, Upload file, REST API, MCP server); only REST registers today, the others are `comingSoon` and cannot be saved (400 `CONNECTION_TYPE_NOT_AVAILABLE`). `ConnectionFormSchemaRule` refuses a form that declares a secret field (a credential is picked by scope name, field type `credential-scope`); the host fails to start with such an engine.
- **One transaction save:** `POST /api/v1/connections/wizard` and `PUT /api/v1/connections/{id}/wizard` create or update the OWNED definition (`ConnectorDefinitions.OwnerConnectionId`), its single Draft version and the connection's Draft revision together (`ConnectionWizardService`, `SqlConnectionWizardStore`), through the existing manifest validator and revision rules. A legacy (not owned) definition is refused (409 `DEFINITION_NOT_OWNED`).
- **One approval:** `connectors.ConnectionSubmissions` (manifest and revision SHA-256), `connectors.ConnectionDraftContributors` (filled by triggers, so legacy saves count too). `POST /connections/{id}/submit`, `GET /connections/submissions/{id}` (generated definition diff with methods, revision diff, credential host line, contributors, the two hashes; ETag is the revision token), `POST /connections/submissions/{id}/approve` (If-Match plus the echoed hashes; a second person with `connectors.publish` who is neither submitter nor contributor, else 403 `MAKER_CHECKER`; 409 `SUBMISSION_STALE`), `POST .../withdraw`. Approval publishes the version and activates the revision in one transaction; any later save supersedes a pending submission; SQL triggers refuse a contributor's activation or approval. The legacy publish and activate routes answer 409 `USE_CONNECTION_APPROVAL` for owned objects.
- **Sample request:** `POST /connections/{id}/tests` with `kind: sampleRequest` and `url` (must be under the Draft revision's base URL; only the validated path is stored); the Runner sends one GET/HEAD through the outbound rules (no redirects at all, credential only under the allowed-hosts rule) and writes a structure-only proposal (`SampleRequestProposalBuilder`: path template, parameter names and types, a schema of types; no value).
- **Import by URL:** `POST /connector-definitions/import/url` queues a `connectors.SpecImportJobs` row; the Runner (`SpecImportWorker`) fetches under the platform allow-list with no credential, no redirects, 2 MiB, 15 s and a content-type allow-list, converts with the offline importer and stores only the proposal; `GET .../import/url/{jobId}`, `POST .../accept` (Draft created as the requester). Signed or credentialed links are refused (`IMPORT_URL_SIGNED`).
- **Draft tools:** `POST /connections/{id}/draft-tools` creates read-only draft tool versions pinned to the Published version through the Agent Catalog writer; 409 `CONNECTION_NOT_APPROVED` before approval (a pin needs a Published version and an Active revision).
- **Audit:** `connectors.discovery.requested`, `connectors.connection.submitted|approved|submission-withdrawn`, `connectors.connection.tools-generated` (Platform API) and `runner.connector.fetch-completed` (Runner; host only, result code, bytes, `credentialUsed`).
- **Revision 1 (review findings WA-F01 to WA-F09, QA-A02 to QA-A05):**
  - **Owned definitions are written only by the wizard (WA-F01):** a legacy draft save (`PUT /connector-definitions/{id}/draft`), a file import (manifest, OpenAPI, Postman) and an import-by-URL accept with a `definitionId` of an OWNED definition are `409 USE_CONNECTION_WIZARD`. New table `connectors.DefinitionDraftContributors` (migration 0054, edited in place) records every INSERT and UPDATE of an owned Draft version (trigger, with or without a Draft revision); the approval service and the triggers 50494 and 50495 refuse a contributor to the submitted revision **or** to the submitted definition version.
  - **No credential from an unbound scope for the wizard's new requests (WA-F02):** `CredentialHostPurpose.TestRequest` is new. For a scope with no allowed-hosts list, even an Active revision gets no credential for a test request or a sample request (`NoListNotPermitted`; the test runs unauthenticated and the row says `NoAllowedHosts`); only the reachability probe, introspection and run calls keep the legacy no-list behaviour.
  - **Smaller fixes:** case variants of a bound scope are still bound (explicit collation, entries normalised with the stored target type, WA-F03); lazy expiry deletes only a still-Pending older row and records an Error when the row is no longer expirable (WA-F04); a test path is refused when the definition cannot be read and the Runner repeats the credential-parameter-name rule (WA-F05); a refused sample request writes `connectors.discovery.requested` Denied (WA-F06); an import URL whose path carries a secret-shaped segment is `IMPORT_URL_SIGNED` (WA-F07); the REQUIRED audit record of a test request or an import request is written before the row exists, under a pre-generated id (WA-F09).
  - **New route:** `POST /api/v1/connector-definitions/import/preview` `{ format: openapi|postman|manifest, content }` returns `{ manifestJson, hint { baseUrl, authType }, skipped[], warnings[] }` with nothing stored; audited as a discovery request (kind `ImportFile`); same importer and 2 MiB limit (413 over the body limit); needs `connectors.manage` (WA-F08).
  - **Contract additions:** every connection summary carries `typeKey` (`rest-api`, `sql-server`), `target` (host, or `server[:port]/database`) and `toolCount` (tenant-wide count of non-archived tools pinned to the connection); the submission view carries `submitterName` and `contributorNames` (`[{ userId, displayName }]`, same order as `contributors`).
  - **Tests added:** gated concurrency tests (two approvers, approve versus save, two submits, allowed-host add and approve, burst limits), rate-limit boundary tests, redirect tests over 301, 302, 303, 307 and 308 for the probe, the sample request, the import and the Draft credentialed test.
- **Known limits:** the Platform API cannot audit its own 403 for a caller without `connectors.publish` (the gateway-wide 401/403 audit is `build-platform-audit`); relational details and the relational registration are part B; draft tools cannot be generated before approval; an approval that loses a race to another approver leaves its Granted record followed by an Error record (the Granted record is written before the lock, by design).

### Connection wizard part B: relational (SQL Server) wiring (since `a1600ab3`)
- **What it is:** the SQL Server type of the wizard and the relational engine's credential, authoring and security gaps (controls W29 to W40 of `docs/architecture/threat-models/connection-wizard.md`). Migration `0055` (provisional number).
- **Vault-delivered login:** `BrokerDatabaseLoginSource` (Runner) leases `{ username, password }` from the Credential Broker: one lease per call for a run (run tenant, the pinned scope, the `ConnectionId`, TTL at most 90 s, revoked when the login is disposed) or the run-less probe lease of a Test or Discover job (`POST /credentials/probe` now takes exactly one of `connectionTestId` and `relationalJobId`). The allowed-hosts decision applies to `Relational` scopes (server and port) and is made before any lease; the login is bound to its server (`LOGIN_HOST_MISMATCH`). Integrated security is used only in Development with `RelationalEngine:AllowIntegratedSecurity=true`.
- **Security conditions:** S1 platform guard by the server's identity after login (`TARGET_IS_PLATFORM`; the Runner reads a fingerprint of its own databases and refuses every connection if it cannot), S2 one system-object rule for the validator, the manifest parser and introspection plus a runtime backstop, S3 query cost guard on by default (`SET QUERY_GOVERNOR_COST_LIMIT`, operator default 100; per connection Default, Custom 1 to 10,000 or Off as revision content, so a change needs a second person; `DB_QUERY_TOO_EXPENSIVE`).
- **Authoring:** `EngineManifestValidator` picks the relational parser and the read-only statement validator for a Relational definition, on the definition routes and the wizard; `GET /api/v1/connections/{id}/revisions/{revisionId}/relational-details` and `PUT /api/v1/connections/{id}/draft/relational-details`; the wizard save takes `relational` (details) and `discovery` (`{ jobId, keys }`) for type `sql-server`. The relational details are part of the revision hash of the one approval, and the approver's revision diff lists them.
- **Test and Discover:** `POST /api/v1/connections/{id}/relational-jobs` `{ kind: test | discover }` (202) and `GET .../relational-jobs/{jobId}`; a row with ids only that the Runner (`RelationalJobWorker`) claims and runs; the Test result shows a code, plain text, write-right warnings and the elapsed time, Discover shows tick-box items (tables and views as read-only operations).
- **Follow-ups closed:** WA-F10 (explicit test kind mapping), WA-F11 (file import routes limited to 10 per user per 10 minutes, 429 `IMPORT_RATE_LIMITED`), WA-F12 (`docs/audit.md` note).
- **Known limits:** the Console has no screens for the SQL Server card yet; the demo lab still authenticates with integrated security unless the Broker holds its login (`scripts/dev-seed-connector-secret.ps1 -UserFromEnv -PasswordFromEnv` seeds one); the machine-name alias of the platform database is refused by the address policy before S1 sees it on this machine.
- **Revision cycle 2 (security review WB-F01 to WB-F06, QA-B01 to QA-B09):** the Runner decides the host for Test and Discover leases too and binds the login to the server the Broker approved (the probe and run lease responses carry `approvedServer` and `approvedPort`; `LOGIN_HOST_MISMATCH` when they differ); a Relational scope with no allowed-hosts list delivers to nobody, for every purpose, Draft or Active (its warning in the scope list says so); the details of a Draft cannot be rewritten while a Test or Discover is open (409 `JOB_OPEN`, with trigger `TR_RelationalConnectionDetails_NoChangeWhileJobOpen` in migration 0055, edited in place, still provisional); the legacy connection routes refuse Relational definitions (409 `USE_CONNECTION_WIZARD`); `SqlRegisteredEngineSource` reports `Relational -> SqlServer`, so the sql-server card becomes available once a Runner registers the engine; disposing a login no longer blocks for the revoke (2 s bound). The job view has `hostDecision` (Listed, NotListed, NoAllowedHosts or Unknown) on a finished `LOGIN_REFUSED` job. A wizard save with `relational` details and the scope on an ACTIVE SQL Server connection creates the next Draft revision with its own details row (`PUT /api/v1/connections/{id}/wizard`).
- **Tools over a SQL Server connection (revision cycle 2):** `SqlToolCatalogStore` now validates a pinned definition version with the engine-aware validator and the registered engines (`IRegisteredEngineSource`, read before the transaction), so `POST /api/v1/connections/{id}/draft-tools` and normal tool authoring work over an approved SQL Server connection. A Relational pin is stored like every definition-backed tool (connector `HttpApi`, operation `definition`; the Runner dispatches by the pinned version's engine); the input schema is derived from the declaration (`RelationalToolSchemaDeriver`: approved query parameters, the fixed read-table argument set with declared columns, none for describe-schema); fixed parameters are refused for Relational tools (`FIXED_PARAMETERS_INVALID`); the tool is published by a second person as usual.

### Email intake (since `81405543`, chunk `build-email-intake`)

**What it is.** A mailbox connection plus an intake. The Runner polls one folder and stores each message's allowed attachments in the artifact store. The Platform API then turns each stored message into a queue item or a workflow run, exactly once.
- Threat model: `docs/architecture/threat-models/email-intake.md`, controls EI-C01 to EI-C49. The owner questions Q1 to Q7 are recorded there as Architect decisions, pending the owner.
- Migration `0059_Intake_EmailIntake.sql` (provisionally `0056`; renumbered when master, with the browser engine's 0056-0058, was merged on 2026-11-20).

**Components**
- `src/EmailIntake/AgentPlatform.EmailIntake.Domain`: pure rules. Sanitisers, the attachment allow-list and magic bytes, the XLSX central-directory check, filename rules, filters, the payload, codes and limits.
- `src/EmailIntake/AgentPlatform.EmailIntake.Application`: the ports (`IMailboxClient` and `IMailParser`), plus the cycle, job, route and dispatcher services.
- `src/EmailIntake/AgentPlatform.EmailIntake.Infrastructure`: SQL stores, the worker, the dispatcher host service and audit. It holds no mail library.
- `src/EmailIntake/AgentPlatform.EmailIntake.MailKit`: the **only** project that references MailKitLite/MimeKitLite (4.18.1, exact pin).
- Mail egress lives only in the Runner (`AgentRunner.Infrastructure/EmailIntake`):
  - the IMAP factory;
  - the Graph client (**off by default, never tested against a real Microsoft 365 tenant**);
  - `MailboxCredentialSource`.

**Database**
- `intake.Intakes`, `IntakeCycles`, `IntakeMailboxState`, `Messages` (the outbox, with the dispatch backoff `NextDispatchAt` and `DispatchAttempts`), `MessageAttachments`, `MessageArtifactGrants`, `TenantRateCounters` and `MailboxJobs` (with a snapshot of the revision's mailbox details, copied when the job is requested).
- `connectors.MailboxConnectionDetails`.
- `execution.RunHistory.IntakeMessageId`, unique when set (`UX_RunHistory_IntakeMessage`: one message starts at most one run).
- `artifacts.Artifacts` changes: `RunId` is now nullable and `IntakeMessageId` is new, with exactly one of the two set. The content-type CHECK keeps the browser engine's five types (JSON, PNG, JPEG, zip, octet-stream) for every artifact and adds PDF, TIFF, CSV and XLSX for intake rows only (the canonical attachment types are PDF, PNG, JPEG, TIFF, CSV and XLSX); `ArtifactContentTypes` and the writer apply the same rule, and the download route names the file by type (`ArtifactContentTypes.Extension`).
- `security.CredentialLeases` gains `IntakeCycleId` and `MailboxJobId`.
- `intake.manage` permission (Admin only).
- Service account `email-intake`, holding only `svc.queues.add-for-intake` and `svc.runs.start-for-intake`.

**Runner**
- `EmailIntakeWorker` takes a SQL lease per intake (`runner:email-intake:<intakeId>`) and runs one cycle. It polls no faster than every 60 seconds (default 120).
- Each cycle:
  1. Checks that the connection is still Active.
  2. Takes one run-less Broker lease per cycle (`POST /credentials/probe {intakeCycleId}`, purpose `MailboxIntake`; an unbound scope is refused). The lease names the server and port the Broker approved; anything other than the server about to be dialled is refused `HOST_MISMATCH` (lease revoked, audited `ApprovedServerMismatch`). Intake cycle leases have their own Broker cap (`CredentialBrokerPolicy:IntakeCycleMaxPerTenantPerHour`, default 360), separate from the probe cap that wizard tests and mailbox jobs use (60).
  3. Connects over TLS. It allows only implicit TLS or STARTTLS, and accepts a certificate pin only for a loopback server in Development.
  4. Selects messages above the watermark that carry neither `$SwyftProcessed` nor `$SwyftRefused`.
  5. Per message: claims it insert-first (with a claim token), downloads it through a capped stream, parses it with MIME caps, applies the attachment allow-list, stores the attachments as intake artifacts, and commits `Stored` with the audit written first.
  6. Marks the message on the server with a keyword, or a keyword plus a move.
- The lease is revoked on every path. A message that fails more than 3 attempts becomes `POISON`.
- Tenant limits: 120 messages per minute and 500 MiB per hour.
- `MailboxJobService` runs the Test and Discover jobs. A job dials the details snapshot stored on the job row, which is also what the Broker decides on, so editing the Draft after requesting a job cannot change where the credential goes.
- Commits and settles of one intake take that intake's lock first, so two Runners that both think they hold the lease wait for each other instead of deadlocking.
- Hourly, intake attachments that no stored message references are expired 24 hours after they were written (the artifact purge then deletes them).
- Outside Development, `EmailIntake:Graph:BaseUrl` and `AuthorityUrl` must be `https://graph.microsoft.com` and `https://login.microsoftonline.com`.
- Both are gated by `EmailIntake:Enabled`, which defaults to **false**. The Runner's Development settings turn it on.

**Platform API**
- `IntakeDispatcher` runs under the SQL lease `platformapi:intake-dispatcher` and is gated by `EmailIntake:Enabled`. It acts as `email-intake`, and the account's permission is re-checked for every message. It lists only Stored messages of **Running** intakes whose backoff has passed (a stopped or paused intake's backlog never fills a batch), **round-robin by tenant** (every tenant's oldest message comes before any tenant's second one, so one tenant's backlog never holds up the others). It re-reads the target and handles each message as follows:
  - For a new run it first checks the tenant's run quota. A tenant at its quota waits: **all** of its workflow-bound Stored messages are deferred 60 s in one update, with no attempt counted and no audit record. Its queue-bound messages keep flowing, and other tenants are delivered.
  - It writes `intake.message.delivery-attempted` (Granted, required) **before** delivering, naming the queue item or run id it is about to create; a failed write delivers nothing. `intake.message.delivered` Granted is written only once the message has really moved to `Delivered`. A failure after the attempt record is written as `intake.message.delivered` Error with its code.
  - Queue target: inserts the queue item and marks the message `Delivered` in one transaction. The item's `Reference` is `email:<MessageId>`.
  - Workflow target: starts one run per message. It looks the run up by message first, the unique index refuses a second run row, and the reservation `email-<MessageId>` is never released once a run row exists. If a run of the message exists but was never handed to the engine (the start failed after the run row was written), the starter claims and dispatches it before the message is marked `Delivered`. If that dispatch fails too, the message stays `Stored` and is retried.
  - Failure: marks the message `Failed` (`TARGET_GONE`, `TARGET_PROJECT_MISMATCH`, `PERMISSION_REVOKED` or `NO_PROMOTED_VERSION`) and pauses the intake.
  - Any other error affects only that message: it stays `Stored` and is retried after a backoff (30 s, doubling, at most 15 minutes).
- Known limit (platform): nothing yet sweeps runs that an HTTP or trigger start left `Queued` (or `Dispatched` with no engine instance) after a failure between the insert and the dispatch. Intake repairs its own runs; a platform sweeper is a follow-up.
- The Runner's tenant rate counters take a per-tenant application lock, so concurrent consumes never over-grant.
- Housekeeping nulls `SenderAddress` after 30 days.
- The details save and the mailbox job requests are audited (`connectors.mailbox-details.saved`; `connectors.test.requested` with kind `MailboxTest` or `MailboxDiscover`), Granted before the write and Denied with the code on a refusal.

**API contract for the Console**

All routes are user routes. A service principal is refused, and the tenant always comes from the caller. The project must exist in the caller's tenant (`IProjectReader`) and the caller must be a member or the tenant Admin (`IProjectAccessPolicy`). An unreachable or non-existent project, a foreign intake and a missing intake all return the same 404. The mailbox details and job routes are tenant-level, because connections belong to no project.

| Route | Permission | Result |
|---|---|---|
| `GET /api/v1/projects/{projectId}/intakes` | `workflows.view` | `IntakeView[]` |
| `POST /api/v1/projects/{projectId}/intakes` (body `IntakeWriteRequest`) | `intake.manage`, plus `queues.manage` for a queue target or `runs.start` for a workflow target | 201 `IntakeView`, created `Stopped` |
| `GET .../intakes/{intakeId}` | `workflows.view` | `IntakeView` |
| `PUT .../intakes/{intakeId}` | `intake.manage` | Stopped or Paused only; Running gives 409 `INTAKE_RUNNING` |
| `DELETE .../intakes/{intakeId}` | `intake.manage` | 204; 409 `INTAKE_HAS_MESSAGES` if it has messages (stop it instead) |
| `POST .../intakes/{intakeId}/start` | `intake.manage` | 409 `CONNECTION_NOT_ACTIVE` if the connection has no approved revision; 403 `TARGET_PERMISSION_MISSING` |
| `POST .../intakes/{intakeId}/stop` | `intake.manage` | `IntakeView` |
| `GET .../intakes/{intakeId}/messages?state=&take=` (1 to 200, default 50) | `workflows.view` | `IntakeMessageView[]` |
| `GET /api/v1/connections/{id}/revisions/{revisionId}/mailbox-details` | `agents.view` | `MailboxDetails` |
| `PUT /api/v1/connections/{id}/draft/mailbox-details` | `connectors.manage` | Draft revision only |
| `POST /api/v1/connections/{id}/mailbox-jobs` (body `{ kind: "test" \| "discover" }`) | `connectors.manage` | 202 `MailboxJobView` |
| `GET /api/v1/connections/{id}/mailbox-jobs/{jobId}` | `agents.view` | `MailboxJobView` |
| `POST /api/v1/connections/wizard` (and `PUT .../wizard/{id}`) with `typeKey: "mailbox"` and `mailbox` | `connectors.manage` | the wizard save (see Wizard card below) |

Error shapes:
- 400 is a validation problem keyed by field, with stable codes such as `FOLDER_INVALID`, `POLL_INTERVAL_INVALID`, `TARGET_NOT_IN_PROJECT`, `TARGET_SHARED_NOT_ALLOWED` and `CONNECTION_INVALID`.
- 409 and 403 return `detail` set to the code.

DTOs, all camelCase:
- **`IntakeWriteRequest`** `{ name, connectionId, folder, processedAction: "Keyword" | "Move", moveFolder?, fromFilter? (address or @domain), subjectContains?, hasAttachment?, pollIntervalSeconds? (60 to 86400, default 120), maxMessagesPerCycle? (1 to 50, default 50), allowedKinds? (pdf, png, jpeg, tiff, csv, xlsx), targetKind: "Queue" | "Workflow", targetQueueId?, targetWorkflowId? }`
- **`IntakeView`** `{ intakeId, projectId, name, connectionId, status: Stopped | Running | Paused, pausedReason, folder, processedAction, moveFolder, fromFilter, subjectContains, hasAttachment, pollIntervalSeconds, maxMessagesPerCycle, allowedKinds[], targetKind, targetId, createdAt, updatedAt, lastCycle: { startedAt, completedAt, resultCode, listed, stored, refused, skipped } | null }`
- **`IntakeMessageView`** `{ messageId, state: Claimed | Stored | Delivered | Refused | Skipped | Failed, reasonCode, senderDomain, receivedAt, createdAt, sizeBytes, attachmentsAccepted, attachmentsRefused, queueItemId, runId }`. It never carries a subject, body, address or filename.
- **`MailboxDetails`** `{ protocol: "imap" | "graph", server, port (993 default), security: "implicitTls" | "startTls", mailboxAddress (Graph) }`
- **`MailboxJobView`** `{ jobId, kind: Test | Discover, status: Pending | Running | Completed | Expired, resultCode, keywordsSupported, moveSupported, folders[] }`

**Queue item and run payload.** The payload is fixed at `schemaVersion` 1: `{ source: "email", untrusted: true, schemaVersion, intakeId, messageId, from: { address, domain }, subject, receivedAt, messageIdHeaderSha256, possibleDuplicate, senderAuthentication: { status, dmarc, spf, dkim }, bodyText (at most 32,000 characters), bodyTruncated, bodyFromHtml, attachments: [{ artifactId, fileName, contentType, sizeBytes, sha256 }], refusedAttachments: [{ fileName, reason, sizeBytes }] }`. The Console must show every field as plain text, with no HTML and no links.

**Wizard card.** The `mailbox` type (`MailboxConnectionTypeRegistration`) is available exactly when a Runner has reported the Mailbox engine with `imap`; otherwise "coming soon".
- **Engine report:** the Runner's `MailboxConnectorCatalog` writes connector type `Mailbox` with two internal operations that are its providers: `imap` Available with `EmailIntake:Enabled`, `graph` Available only with `EmailIntake:Graph:Enabled` too, otherwise Planned. `SqlRegisteredEngineSource` reads Mailbox's providers from those rows. No tool can pick them (internal) or run them (no runtime).
- **Save:** the body adds `mailbox: { protocol: "imap" | "graph", server, port, security, mailboxAddress }` (no secret member) and `credentialScopeName` (target type `Mailbox`). One transaction writes the owned definition (engine `Mailbox`, provider = protocol, icon `mail`, manifest with no operations), its Draft version, the Draft revision (`mailbox:details`, no parameters) and the details row. Codes: `DETAILS_REQUIRED`, `SERVER_INVALID`, `PORT_INVALID`, `SECURITY_INVALID`, `MAILBOX_INVALID`, `PROTOCOL_INVALID`, `PROTOCOL_NOT_AVAILABLE` (graph not reported), `MANIFEST_INVALID` with `OPERATIONS_NOT_ALLOWED` or `AUTH_INVALID`.
- **Approval:** the details are revision content (in the revision hash and the approver's diff); submitting needs the details and a credential scope (`CREDENTIAL_REQUIRED`); a protocol other than the definition's provider is `PROTOCOL_MISMATCH` (create a new connection to switch protocol). The ONE approval needs a second person, as for every connection.
- `PUT .../draft/mailbox-details` and the mailbox jobs accept only a connection whose definition engine is `Mailbox`; a details save makes the caller the revision's author (a contributor).

**Console screens**
- **Wizard, Mailbox (email) card:** `wizard/mailboxAdapter.ts` plugs into the per-type adapter seam. Details (IMAP server, port, implicit TLS or STARTTLS, mailbox login by name, no secret field), Test and Discover through the mailbox jobs (`useMailboxJob`, `MailboxPanels.tsx`, wording in `mailboxMessages.ts`), Review without a "Will read" row. The `mail` and `mailbox` icon keys are in `typeIcons.tsx`.
- **Mailbox connection page:** Details tab (`MailboxDetailsSection.tsx`, editable on the Draft, frozen otherwise), Test tab, and an **Email intake** tab (`connectors/intake/`: `EmailIntakeTab`, `IntakeFormDialog`, `IntakeMessagesTable`, rules and wording in `intakeModel.ts`). The project comes from the `projectId` URL parameter, with a picker. Start, Stop (confirmed), Edit, Delete (confirmed) and New intake need `intake.manage`.
- **Email as text:** `features/runs/queues/QueueItemEmailView.tsx` (shown in the run input on the run detail page). Plain text only; its test reads the source and refuses any HTML sink.
- **Client:** `IIntakeClient` and `HttpIntakeClient` (`shared/api`), registered as `intakeClient`.

**Known limits**
- The Console has the Mailbox card, the Email intake tab and the email text view (below). Microsoft 365 is not offered in the Console: the card does not say whether Graph is available, so the protocol is fixed to IMAP there and the page says Microsoft 365 is not available yet. No server route returns a queue item's content, so the email view is shown in the run input (run detail) and not yet in the queue item list.
- Switching a mailbox connection between IMAP and Graph needs a new connection (the provider is fixed on the owned definition).
- No queue consumer writes `MessageArtifactGrants` yet (the Runner role may insert them: migration 0059 revokes the draft script's INSERT deny).
- The demo lab's smtp4dev serves plaintext IMAP, which intake refuses. Use `scripts/email-test-server.ps1` (GreenMail with IMAPS on 127.0.0.1:6893).
- The XLSX check trusts the sizes declared in the archive (R-E4).
- `untrusted:true` is a label only; enforcement is Q4.
- `intake.manage` is Admin only, and a tenant Admin reaches every project. Delegating it to a non-Admin persona would need the target permission checked in the intake's project, not only at tenant level (threat model EI-C39 note).

### Console polish, not yet merged (branch `feat/console-polish`, chunk `build-console-polish`)
Console only: no backend, API, schema or migration change.
- **One look:** the light theme has a tinted page, white cards with depth, a header strip on each section, brand-red primary buttons and active tabs, control borders at 3:1 or better, and a real disabled look (flat grey with a dashed edge, not faded). Dark follows. New tokens in `design-tokens/tokens.css`: `control-border`, `disabled-bg/ink/line`, `section-head`.
- **Shared parts** (`src/shared/ui`): `StatusLine`, `StickyActionBar` with `GuardedButton` (enabled, disabled with the reason beside it and tied by `aria-describedby`, busy), `Section`, `CollapsibleSection`, and `versionStatus` (the wording of the status line).
- **Agent editor:** one status line, six tabs (Basics, Agent instructions, Input and output, Tools, Limits, Advanced), a sticky Save draft / Publish bar, version history and where-used collapsed. Schemas are a field list that keeps every other keyword as written and nests to any depth, so every starter template opens in it (tested against the six shipped templates); the JSON text is under Advanced and is the same value.
- **Tool editor** and **connection page:** the same pattern (status line, short cards, sticky bar, collapsed history; the tool's input schema as JSON under Advanced). The connection page says "version" for what the server calls a revision. The wizard keeps its steps; its step list, type cards and Review summary use the new look.
- **Page purpose lines** added to Runs, Approvals and Environments.
- **Unchanged on purpose:** every permission check, maker-checker rule, confirmation dialog and credential-by-name rule. **Limits:** the nav structure is unchanged (findings are in the build report); a `$ref` in a schema is kept as written and shown as a kept keyword, not as an editable shared definition.

### Console (frontend/console)
- **Connector credentials in Agent Hub (merged at `03c9da80`):** the connection form states the credential scope rule (letters, digits and inner hyphens, 1 to 40 characters, bound to the tenant) and that the secret lives in the vault; a fixed parameter that collides with the credential's name is shown as an error; the `databaseLogin` auth type is listed (the HTTP engine refuses it); Test connection words a 401 or 403 differently for a Draft revision (tested without the credential, so expected) and an Active one (the credential was rejected); help pages `connections.md` and `agent-hub.md` updated. There is no audit viewer screen yet (the Admin audit API below has no Console page).
- **Navigation:** one definition, `NAV_GROUPS` in `frontend/console/src/app/navConfig.tsx`.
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
  - **Moved panels:** `VersionHistoryPanel`, `PromotionPanel`, `GraphDiffView`, `ReadOnlyGraphView` and `TriggersPanel` live in `src/features/release/components`, one copy each.
  - **Browser test:** `e2e/release-console.spec.ts`, with `E2E_REAL_STACK=1`, `E2E_WORKFLOW_ID` and `E2E_WORKFLOW_NAME`. The preview origin must be allowed through `Cors:AdditionalOrigins`.
  - **Gitignore:** `.gitignore` ignores `[Rr]elease/` build folders, with a negation for `src/features/release`. Check that new files there are tracked.
- **Run detail (since `cddd533`):** the workflow graph of the exact version the run used (Studio's `GraphCanvas` in read-only mode) on the left, details and timeline on the right, with a resizable divider and a collapsible timeline.
  - Overlay: done, running, failed, waiting for approval, waiting on a timer, retrying, cancelled and not reached, each with an icon and outline as well as colour, plus taken edges and a legend. Selection is held in `?step=` and linked to the timeline.
  - Step details drawer: Previous/Next and arrow keys; status, timing, input, output, attempts ("Attempt 2 of 3"), model, tokens and cost, errors and approval details. It reads when opened and refreshes every 5 seconds only while the step is live and the tab is visible. No raw view.
  - Limits: a `workflow.call` links to the called workflow because sub-workflows share the parent's run ID; taken edges and timer waits are inferred from the timeline; node positions use the workflow's current saved layout. Browser test `e2e/run-visualizer.spec.ts` (real stack only).
- **Project scope (since `361234f`):** held in the URL as `?projectId=` (shared `useProjectScope` hook; `ProjectDropdown` with an explicit "All projects", sent to the server as an unscoped query). Used by Dashboard, Workflow Studio, Environments, Runs, Queues and Assets; Projects uses `/projects/:projectId`. Nav links to these pages carry the current project. No stored selection (the localStorage store is gone). Known limit: Studio's asset picker narrows the tenant asset list on the client.
- **Brand (since `ec86101`):** the Console is **Swyft** (tagline "Agent orchestration"). Header: the gold chip logo, a divider and the name on a red band (`#D71E28`) with a gold rule, identical in light and dark. Light mode is warm paper with a red accent; dark mode is graphite with a gold accent, red only in the band. Public Sans and IBM Plex Mono are bundled, woff2 only (`src/shared/theme/fonts.css`). Running badges, the run graph's running state and informational alerts use a blue info tone, and the Studio approval step is gold, so red means only the brand and errors. Danger buttons are outlined and danger pills lead with a cross. Every text pair meets WCAG AA (`frontend/console/scripts/contrast.mjs`). Code names, routes and packages are unchanged.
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
