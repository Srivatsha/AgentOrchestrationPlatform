---
name: build-repo-restructure
description: Housekeeping — group the src project folders into one folder per component (option A), keep tests flat, keep the Skeleton projects; a mechanical move with no code changes, done only when no chunk branch is open.
---

# Build: Group src Projects by Component

## Tier & dependencies
- Housekeeping, no tier. **Order (owner, 2026-11-17): only after the current chunks are completed** (`build-connector-framework` and `build-workflow-names-per-project` merged), and before any other chunk branch is opened. Nothing may run in parallel.
- Security depth: **none** (no behaviour change).
- Run by the **Backend Architect**, with **DevOps Dev** (scripts, Docker, CI) and **QA Engineer** (full suites). At most two revision cycles.

## Source of truth: owner decisions, 2026-11-17
1. **Option A:** `src/<Component>/AgentPlatform.<Component>.<Layer>/`, one folder per component. **Project names, assembly names and namespaces stay exactly the same**, so no C# code changes.
2. **`tests` stays flat**: no per-component folders.
3. **Keep the `Skeleton` projects**, moved into `src/Skeleton/` like any other component.

## Target layout (20 component folders, 65 projects)
- `AgentCatalog`, `AgentHarness`, `AgentRunner` (includes `.Worker`), `AgentRuntime`, `AgentToolkit`, `ApprovalsHitl`, `AssetsService`, `Coordination`, `CredentialBroker` (includes `.Api`), `DataModel` (`.Migrations`), `IdentityAccess`, `LlmGateway`, `MultiTenancy`
- `Observability` (includes `.OpenTelemetry`), `PlatformApi` (`AgentPlatform.PlatformApi` and `.Security`), `ProjectsService`, `QueuesService`, `Skeleton`, `WebApiGateway` (includes `.RunStatusRepair`), `WorkflowRegistry`

## Deliverables
1. **Move with `git mv`**, so history follows the renames. Delete the two empty leftover folders `src/AgentPlatform.WorkflowRegistry.Worker` and `src/AgentPlatform.ApprovalsHitl.Worker`. They have no tracked files; look before deleting.
2. **Rewrite every path by script**, never by hand:
   - every `ProjectReference` (src and tests);
   - `AgentOrchestrationPlatform.sln` (project paths, plus **solution folders** mirroring the component folders);
   - Dockerfiles, `docker-compose.yml`, `infra/k8s`, CI workflows;
   - `scripts/dev-up.*`, `scripts/dev-services-up.*` and any other script that names a project path;
   - Console or test files that reference project paths;
   - `CLAUDE.md` (Layout section and any path), `docs/*`, `planning/*` path mentions, the `.claude/skills/*` briefs and agent definitions, and `.claude/agent-working-rules.md`.
3. **Verify nothing points at the old layout:** a grep for `src/AgentPlatform.` and `src\AgentPlatform.` (old one-level paths) returns only intentional history mentions, such as the implementation log.

## Definition of done
- `dotnet build AgentOrchestrationPlatform.sln` clean.
- **Every** backend test suite and the Console vitest pass, against a test database (`AGENTPLATFORM_TEST_DATABASE`), with counts in the report.
- `scripts\dev-services-up.ps1` starts all three hosts and the Console from a worktree on side ports (8800/8843/5190) against a test database.
- `docker compose config` and `kubectl kustomize` succeed (if available).
- `git log --follow` works on a sample moved file.
- One commit for the move and one for path rewrites is fine; no behaviour change.

## Do not
- Do not rename any project, assembly or namespace.
- Do not touch `AgentPlatformDev` or the owner's ports.
- Do not start while any other chunk branch is open.

## Isolation
- Branch `chore/repo-restructure`, worktree `C:\wt\restructure`, database `AgentPlatformRestructure` for tests. Follow `CLAUDE.md` and `.claude/agent-working-rules.md`. Every migration-tool run passes `--connection-string`.
