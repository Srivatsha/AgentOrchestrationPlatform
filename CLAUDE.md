# AgentOrchestrationPlatform

A .NET 8 platform for building, promoting and running agentic workflows. It has two halves:
- **Authoring:** Workflow Studio, inside the React Console.
- **Execution:** a Durable Task Framework (DTF) orchestration on SQL Server that calls the Agent Harness, Toolkit, Runtime, LLM Gateway and Credential Broker, and pauses for human approvals.

Every agent and session reads this file first. Keep it short and true; the details live in the documents linked below.

## Read next
- `.claude/agent-working-rules.md`: **read before your first command.** Tool, shell and failure rules learned from 569 failed tool calls. In short: after a failure, diagnose and fix once, and stop after two; put multi-line scripts in a file, never inline; Bash is Git Bash and PowerShell is 5.1 (no `&&`); Read before Edit; no `/tmp` paths; no `sleep` polling.
- `docs/platform-status.md`: what is implemented today, per component, with its endpoints, tables and known limits.
- `docs/implementation-log.md`: a running log of what landed and when, newest first.
- `docs/local-development.md`: how to start the database, services and Console, and apply migrations.
- `.claude/build-status.md`: the build ledger, with every chunk's review verdicts.
- `.claude/skills/master-build-orchestrator/SKILL.md`: the build plan and process.
- `planning/`: the target design. `component-technical-specification.md` (§§1–23) and `data-model-specification.md` describe what should exist; `docs/platform-status.md` describes what does.

## Layout
- `src/<Component>/AgentPlatform.<Component>.{Domain,Application,Infrastructure,Api|Worker}`: one folder per component (22 of them, e.g. `src/PlatformApi`, `src/Artifacts`, `src/Secrets`), Clean Architecture inside. Project, assembly and namespace names carry no folder prefix.
  - Domain references nothing.
  - Application references only Domain.
  - Only `Program.cs` imports Infrastructure.
- `src/DataModel/AgentPlatform.DataModel.Migrations/Scripts/Schema/NNNN_*.sql`: DbUp migrations, applied in number order.
- `tests/AgentPlatform.<Component>.Tests`: xUnit. Many integration tests need the real SQL Server.
- `frontend/console`: React, Vite and Tailwind. `src/app` (shell, router, nav, header and footer), `src/features/*` (one folder per area: dashboard, studio, agent-hub, release, runs, approvals, projects, admin, models, help, auth; Studio is `src/features/studio`) and `src/shared/*` (ui, api, hooks, theme, test). `@/` is an alias for `src/`; imports across a feature boundary use it. Tests sit next to the file they test and run with vitest.
- `scripts/dev-up.ps1` sets up the infrastructure and migrations. `scripts/dev-services-up.ps1` (and `.sh`) starts the three .NET hosts (Platform API, Agent Runner Worker, Credential Broker) and the Console.
- `src/PlatformApi/AgentPlatform.PlatformApi` is the one API host: it composes the Gateway, Workflow Registry and Approvals components (each keeps its own Domain/Application/Infrastructure), plus the trigger scheduler and SLA escalations as background services under SQL leases. Service routes live under `/internal/v1`.

## Build and test
```powershell
dotnet build AgentOrchestrationPlatform.sln
dotnet test tests/AgentPlatform.<Component>.Tests
cd frontend/console; npm run build; npx vitest run
```
- **Locked files:** when the dev services are running, `dotnet build` in the main folder fails with MSB3027 "file is locked" errors. These are not compile errors. Stop the services, or build in a separate worktree.
- **Test database:** integration tests refuse to run unless `AGENTPLATFORM_TEST_DATABASE` names a test database, and they always refuse `AgentPlatformDev`. Every run uses `AgentPlatformOwnerTest` (`$env:AGENTPLATFORM_TEST_DATABASE='AgentPlatformOwnerTest'`). **Only two databases exist, `AgentPlatformDev` and `AgentPlatformOwnerTest` (owner, 2026-11-20): never create, recreate or drop a database.**
- **Fixed test tenants and users (owner, 2026-11-28; built in step 16, c2a710ef):** tests use the fixed tenants (Dev Tenant, Acme Corp, Test Main `33333333-3333-3333-3333-000000000001`, Test Settings `…0002`, Test Isolation `…0003`), 25 fixed users (`44444444-4444-4444-4444-0000000000NN`) and 5 fixed service accounts (`55555555-…`), defined in `tests/Shared/FixedTestData.sql` and used through the linked `tests/Shared/FixedTestData.cs` (`EnsureAsync`, `LockAsync`, `UniqueName`, `CreateScope`) and `TestTenantHold`. New tests never insert tenants, users, roles or service accounts; `FixedTestDataGuardTests` enforces it with an exemption list that may only shrink (follow-up 16c). Everyday tests work in Test Main with `tst-` names and scope assertions to their own rows; Acme is the foreign tenant. Tests that change quotas, settings, personas, membership or provider keys hold `LockAsync` on Test Settings; whole-tenant semantics hold Test Isolation; lock order Settings then Isolation, release in `finally`. A held tenant is not empty (published rows are immutable): compare before and after. Clean up with `IAsyncLifetime` or `await using` (xunit never calls `IAsyncDisposable` on a test class), and cancel runs a test starts. `scripts/dev-cleanup-test-data.ps1` (dry run unless `-Apply`, OwnerTest only) removes leftovers and `tst-` published rows older than an hour, never Dev Tenant, Acme, the fixed data or seed users.
- **Expected test failures:** none. The persona seed tests look up role IDs by name, so the whole suite passes on any migrated and seeded database. The Console suite runs on 4 workers with a 30s timeout (`VITEST_MAX_WORKERS` overrides) and is stable on this machine; always run vitest from an upper-case `C:\` path.
- **Before merging:** any chunk that touches approvals, permissions, project membership, service tokens, orchestration or the Runner must run the **full AgentRunner suite**, not only its own suites. Its crash-recovery (replay) tests resolve approvals end to end. On 2026-11-18 a membership change broke them, and nobody noticed because the suite wasn't run. The suite needs port 8843 free (its test Credential Broker), and it builds the Broker in its own folder, so run it from a worktree, not the main folder while services are up. Side-port test runs put their Broker on 8844, never 8843.

## Shared resources: do not touch from a build chunk
- **Database:** `.\SRI` / `AgentPlatformDev` (Windows auth), used by the owner's running services.
- **Ports:**
  - Platform API 5000 (Gateway, Registry and Approvals routes; the Console calls only this)
  - Credential Broker 8443
  - Console 5173–5180
- **`master`:** the owner's other session commits to it directly.

## Isolation recipe for build chunks
1. Create a worktree at a short path, such as `git worktree add C:\wt\<short> -b <branch> master`. Long paths fail with "Filename too long".
2. Use the shared test database `AgentPlatformOwnerTest`. Do not create a database of your own. If your branch adds a migration, apply it to OwnerTest with the migration tool and `--connection-string` pointed at OwnerTest; never drop or rebuild it.
3. Point tests at that database with one environment variable, no overlay: `$env:AGENTPLATFORM_TEST_DATABASE = 'AgentPlatformOwnerTest'` (PowerShell) or `export AGENTPLATFORM_TEST_DATABASE=AgentPlatformOwnerTest` (bash), then `dotnet test` from your own worktree. Every test project reads it through `tests/Shared/TestDatabase.cs` (letters, digits and underscores only), and web-host test factories point the host connection strings at it. There is no fallback: an unset variable, or one naming `AgentPlatformDev`, stops the tests with a message. New test projects must link that file instead of writing a database name. To prove nothing leaks, sample `SELECT DISTINCT DB_NAME(dbid), hostprocess, program_name FROM sys.sysprocesses WHERE dbid = DB_ID('AgentPlatformDev')` during a long run: only the owner's service processes may appear.
4. Use non-default ports, such as 61xx.
   Set `MSBUILDDISABLENODEREUSE=1` (or pass `-nodeReuse:false`) for every build and test, and run `dotnet build-server shutdown` when you finish. Idle MSBuild workers left behind by agents starved SQL Server of memory on this machine.
5. Never push and never merge to `master`; the owner approves merges.

## Rules that bite
- **Migrations:** take the next free number at the time you finish, not when you start. The last one is `0085` (simple approvals, on branch `feat/simple-approvals` until merged).
- **Documentation:** every file gets a header comment, and every method gets a doc comment, with a "Steps:" walkthrough when it has logic. Architects reject chunks that miss this.
- **Logging:** use NLog only. No `Console.WriteLine` and no `AddConsole()`.
- **Tenancy:** never trust a client-supplied tenant, user or resolver ID. Validate project IDs with `IProjectReader`.
- **Project access:** a caller reaches a project only as a member or tenant Admin. Use `IProjectAccessPolicy` (ProjectsService); never write a second membership check. Items in a project the caller cannot reach return the same 404 as missing ones.
- **Callers:** every request is a user principal (personas) or a service principal (service account plus `svc.*` permission set in `tenancy.ServiceAccounts`/`ServicePermissions`/`ServiceAccountPermissions`). User routes refuse service principals; `/internal/v1` refuses users. Never give a service account a persona or a user a `svc.*` code.
- **Service tokens:** RS256/ES256. The Runner holds the private key; the Platform API holds only the public key. Dev keys are generated into git-ignored folders; never commit key material.
- **Lease tests:** any test that queries `sys.dm_exec_sessions`/`dm_tran_locks` or KILLs a session must filter on `DB_ID()`; the owner's Platform API holds a lease session on the same SQL instance.
- **Secrets:** every platform secret (keys, signing keys, connection-string passwords, Broker credentials) comes through `IPlatformSecretProvider`; production refuses secrets from configuration or the environment; no vault SDK or vault HTTP code outside `src/Secrets/*Adapters*`; never log a secret name or value. See `docs/secrets.md`.
- **Connectors:** operations are data in `connectors.ConnectorOperations`; only Available operations may be used, and today only HttpApi `request` has a runtime (`ConnectorOperationRule.HasRuntime`). Node types come from `NodeTypeDescriptorCatalog`, which Studio must match exactly.
- **Tool archive:** `tools.archive` (Admin only) gates archive, unarchive and `?includeArchived=true`. Tool publish stays maker-checker (`tools.publish`).
- **Telemetry:** only `AgentPlatform.Observability.OpenTelemetry` and the hosts reference `OpenTelemetry.*` (architecture test). Component code uses `ILlmSpanEmitter`, `ILlmCallTelemetryPublisher` and System.Diagnostics, with names from `TelemetryAttributeNames` and `TelemetryNames`. Never put secrets, key ids, prompts or run ids in span attributes or metric labels.
- **Audit (owner, 2026-11-18):** every security-sensitive action (credentials, sign-in, users, personas, membership, publish, promote, approvals, runs, assets, keys, connections, and every 401/403) writes an audit record through `IAuditWriter` (`src/Audit`, from `build-connector-credentials`), granted and denied alike: caller identity, remote IP (forwarded IP only from trusted proxies), reported caller host, our machine and service, trace id, tenant, project, outcome and reason. Append-only and hash-chained; never secrets, tokens, vault paths or key ids. NLog and OpenTelemetry are operational telemetry, not the audit trail. See `docs/audit.md`.
- **No hard coding for anything that can scale and grow (owner, 2026-12-02).** Catalogs, types, operations, categories, field types, styles, limits and caps live in seeded `ref.*` tables or tenant settings, never in a C# or TypeScript list. Code keeps only what must execute (adapters, engines, renderers), plus a check that every data row has its adapter (the `ConnectorOperationRule.HasRuntime` pattern). Architects reject chunks that hard-code a growable list.
- **Orchestration code** must stay deterministic and replay-safe. Do I/O in activities. Version any change to orchestration steps.
- **Commits:** no `Co-Authored-By` trailer and no mention of an AI model, assistant or tool in commit messages or PR descriptions. The owner's rule overrides any default attribution.
- **Status docs:** when a chunk lands, update `docs/platform-status.md` and add an entry to `docs/implementation-log.md`. A chunk that changes user-visible behaviour also updates its page in `frontend/console/src/features/help/content/`.
- **`register-agent.js`:** `node .claude/tools/register-agent.js` only prints; add roster entries to `.claude/agent-roster.json` with an anchored edit.

## Owner decisions in force
- **Identity:** Keycloak first, behind a provider-neutral OIDC seam (spec §20). Database personas are the only authorization authority.
- **Agents:** reusable, versioned objects that workflows pin by version (spec §21).
- **§23 defaults, confirmed 2026-11-07:** a rejected approval ends the run `Cancelled`. The selected project is held in the URL, with an explicit "All projects" choice. Destructive actions ask for confirmation. Manual re-queue applies to Failed or Abandoned items only.
- **Tier 12** (connectors, knowledge store, deployment target) waits for a separate owner discussion. Don't schedule it.
- **Console nav:**
  - Overview: Dashboard
  - Build: Workflow Studio, Agent Hub (agents, templates, tools, node types; for developers and business users, who create agents on top of connections)
  - Release: Environments
  - Execution: Runs (with a Queues tab), Approvals
  - Configure: Projects (with project and shared assets), Connections (connections, connector definitions, email intakes; tenant and project admins only, owner 2026-11-25), Access (people, roles, approval rule; replaces Users and Personas, owner 2026-12-02; the word "persona" is code-only, the screen says "role"), Models
- **Product names:** the workflow builder is "Workflow Studio". Agents, tools, connectors and node types live in **Agent Hub** (owner, 2026-11-12; formerly planned as "Library"; not "Marketplace", which would imply third-party listings). The chunk keeps its id `build-library-console`.
- **Runner names (owner, 2026-12-03; ADR 0008 A1):** **Personal Runner** (a person's PC, acts on their behalf, no machine key) and **Hosted Runner** (server, VM or container, machine key); runs read "On behalf of <person>" or "For the project". Never write "attended" or "unattended" anywhere: docs, briefs, queue, help pages or screens.
