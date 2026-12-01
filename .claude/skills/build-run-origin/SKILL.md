---
name: build-run-origin
description: Tier 10 (owner, 2026-11-29/30; mockup approved) - show who or what started each run (Runs list "Started by" column and a type filter), and on run details where it ran (machine and a fixed Runner ID) and as which OS account, recorded at run start and at each resume after a wait.
---
<!-- File: SKILL.md. Build brief for run origin. Mockup approved by the owner 2026-11-30: https://claude.ai/artifact/SGZHbwnNR5TiZbdnwwiwSc (artboard 1 Runs list, artboard 2 Run details). -->

# Build: run origin (Started by, Ran on, Run as)

## Owner decisions (2026-11-29/30)
- **Runs list:**
  - A **Started by** column between Status and Started. A person shows their display name, with " · Run again" for a rerun. A trigger shows `<Type> · <trigger or source name>`, for example "Queue · Swyft Demo invoices", "Email · Swyft invoices inbox", "Schedule · Monday report" or "Webhook · <name>".
  - A **Started by filter by type only**: Anyone, People, Queue, Email, Schedule, Webhook. Trigger details appear only in the column value.
- **Run details:**
  - Under the title and the existing "Started … · took … · project" line, ONE compact row: **Started by** (as in the list) · **Ran on** `<machine name>` (`<Runner ID>`) · **Run as** `<OS account>`.
  - A short line "Resumed on `<machine>` after approval" appears only when the run continued on a different Runner after a wait.
  - Keep it minimal. No explanatory text on the page.
- **Run as is visible to everyone who can see the run.** It is the account name only, never a password, token or credential.
- **ADR 0005 §3.3:** one run, one machine. A run normally keeps its Runner, and the exceptions are an ephemeral machine replaced during a wait, or an Admin moving a waiting run. So this records the Runner at run start and at each resume after a wait (approval, timer), not per step.

## Scope
1. **Fixed Runner identity.**
   - Each Runner gets a stable Runner ID that survives restarts: configuration `AgentRunner:RunnerId`, else generated once and persisted in a file under the Runner's data folder, never in the repo.
   - It also reads its machine name (`Environment.MachineName`) and OS account (`Environment.UserDomainName\Environment.UserName`) at start.
   - Logged once at start-up, with no secrets.
2. **Recording.** A new table, `execution.RunExecutionHosts`:
   - Columns: RunId, Sequence, RunnerId, MachineName, RunAsAccount, Reason (Start | Resume), RecordedAt, TenantId.
   - Written by an activity at run start and after each wait resumes.
   - Migration at the next free number when you finish; the last is `0080`.
   - Orchestration change: gate it with the run-input flag pattern of build-run-failure-status and FailureEdgeExclusive (default off, set by the Gateway dispatcher), so runs in flight replay unchanged.
   - The activity is idempotent per (RunId, Sequence).
   - Child runs, if any, record their own row.
3. **Read model and API.**
   - Run list and run detail responses gain: `startedBy {kind: Person|Queue|Email|Schedule|Webhook, label, isRerun}`, plus on detail `ranOn {machineName, runnerId, runAs}` and `resumedOn {machineName, runnerId, runAs, after}` (optional).
   - Labels come from existing data: StartedByUserId with the user display name; TriggerId with the trigger type and name, including the queue name for Queue triggers and the intake name for email-born runs; RerunOfRunId.
   - The list supports `startedByKind` filtering server-side, with the same project access rules (IProjectAccessPolicy), tenant from claims, and no N+1.
   - Older runs with no host row show no Ran on or Run as.
4. **Console:**
   - Runs list column and type filter, held in the URL like the other filters.
   - Run details compact row and the optional Resumed line, exactly as in mockup artboard 2.
   - Help page `runs.md` updated with two sentences.

## Out of scope
- Machine registration, groups and moving runs (ADR 0005 build).
- Showing the platform service account.
- Per-step host records.

## Tests
- **Runner ID:** stable across restarts (persisted file), and configuration override.
- **Recording:** the activity writes Start, and Resume after an approval wait (a real DTF test), and stays idempotent on replay. With the flag off, nothing is written and replay is unchanged.
- **Labels:** a person, a rerun, and each trigger type (Queue, Email, Schedule, Webhook).
- **Filter:** by kind, project scoping, and a foreign project excluded.
- **Console:** column, filter, details row, Resumed line only when the runner differs, and older runs without host data.
- **Merge:** the full AgentRunner suite is mandatory, because this touches orchestration and the Runner.

## Rules
- Follow CLAUDE.md: OwnerTest only, the fixed test data, header and doc comments with "Steps:", NLog only, no AI mention in commits, never push or merge.
- If a tool call is refused, stop and report it; never work around it.
- Isolation: worktree `C:\wt\origin`, branch `feat/run-origin`, ports 71xx.
- Reviews: QA mandatory (replay and idempotency), and a Security look at what is recorded (names only, no secrets, visible to run viewers by owner decision).
