---
name: build-run-readiness
description: Queue step 17.1c (owner 2026-12-03, after the 17.1b demo runs wasted tokens on failures that were knowable up front; mockup https://claude.ai/artifact/5mUjiNky5fkpfWSE4Xju3t) - readiness checks that run before any model call. One check service used in three places (run start, Promote panel, Studio "Check readiness"); a run that fails a check ends "Not started" with zero tokens; refusals that a retry cannot fix stop that tool or agent being offered again in the step. Checks are data (ref table) with one adapter per check. Starts after 17.1b merges.
---

# Build: Run readiness checks (queue step 17.1c)

## Why (owner, 2026-12-03)
In one afternoon the "6. Invoice Specialists" demo failed five times. Each failure was found only after model turns were paid for:

| Failure | Could a check have caught it before the model? |
|---|---|
| Login missing from the vault (empty dev logins file) | Yes: Broker presence check |
| Login scope never declared | Yes (fixed at promote in 17.1b revision 2) |
| Run input without `payload` | Yes: input against the workflow's input fields |
| Lead allowance too small (6 turns for lead plus 2 callees) | Mostly: warning |
| Column name guessed with the wrong case | No (model behaviour; fixed by 17.1b revision 3) |

The lead also called each specialist twice after a sign-in refusal that no retry could fix.

## Scope

### 1. One readiness check service
- **Check list as data:** `ref.ReadinessChecks` holds CheckCode, Label, Description, Severity (Block or Warn), AppliesAt (Run, Promote, Studio; flags), IsAvailable and SortOrder. Code keeps one adapter per check plus a startup and test rule that every available row has an adapter (the `ConnectorOperationRule.HasRuntime` pattern).
- **Starting checks:**
  - `LOGIN_PRESENT` (Block): every login the run will check out exists in the vault. This covers the workflow's declared scopes and each project link login reached through capabilities and delegates, three levels deep, using the 17.1b revision 2 `AgentScopeCollector` path.
    - The Broker answers present, absent or unknown, and never sends the value.
    - Unknown is a warning, not a block.
    - It reuses the existence-only `ISecretPresenceChecker` behind a new synchronous Broker route for service principals with a new `svc.*` permission.
  - `INPUT_SHAPE` (Block, Run only): the run input satisfies the bindings the first steps need (for example `input.payload`).
  - `CONNECTION_REACHABLE` (Block): each connection the run uses answers a cheap test from the execution zone.
    - Results are cached per connection. The time to live is a tenant setting, default 5 minutes.
    - It never probes a target more often than that.
  - `MODEL_KEY_PRESENT` (Block): the project's model route for each agent has a key.
  - `PINS_PUBLISHED` (Block): every pinned agent and callee version is published and not archived, at every level.
  - `ALLOWANCE_FITS` (Warn): the lead's MaxIterations covers itself plus its callees. It uses the same formula as the editor hint in `agent-hub/delegateWords.ts` (3 per pinned agent plus 2), moved to one server-side place that the Console reads.
- **Result:** a list of `{checkCode, severity, passed, message, objectRef}`. Messages are plain words, with no secret, vault path, host, key id or SQL text.

### 2. Run start
- **Where it runs:** in the Gateway, inside `IWorkflowRunDispatcher` (`DurableTaskWorkflowRunDispatcher`), before `CreateOrchestrationInstanceAsync`. Manual runs, triggers, queue dispatch and run-again are all covered. No orchestration change and no version bump.
- **On a Block failure:**
  - The run row is written as Failed with reason code `NOT_STARTED` and the failed checks are stored.
  - No orchestration starts and no model is called.
  - A queue item goes to Failed with the same reason, so the existing manual re-queue works after the fix.
- **Warnings** are recorded on the run and don't stop it.
- **Overhead:** at most about 2 s added per run, with cached results reused.
- **Audit:** one record per blocked run.

### 3. Promote panel and Studio
- Promote panel: a "Ready to run" section for the target environment. A Block failure disables Promote; a warning needs a confirm. It shows "Logins this version uses" with "via <agent>".
- Studio: a "Readiness" tab with an environment choice and a "Check readiness" button, so the checks can run before submitting.
- Run page: a "Not started" chip, a banner, the failed checks with links (Open connection, Open agent) and "0 tokens · $0.00". The runs list shows the chip; the queue item shows the reason.

### 4. No second try after a refusal that can't succeed
- **The refusal list is data:** a column on the error-code reference data, or `ref.NonRetryableCodes`. It covers the 17.1b codes CALLEE_LOGIN_REFUSED, LOGIN_NOT_CONFIGURED, COLUMN_NOT_DECLARED (after revision 3 case matching), DELEGATE_ARCHIVED, DELEGATION_NOT_ALLOWED, SCOPE_NOT_DECLARED and the like.
- **The Harness's response:** after such a refusal, it stops offering that tool, capability action or callee for the rest of the node. The next model turn is told in one line that the tool or agent is not available.
- **Run page:** the row shows "Not offered again in this step".
- **The Harness change:**
  - It changes the tools offered across model turns. The Harness is not orchestration code, so replay is unaffected, but confirm this.
  - The callee path and the capability path both follow the rule.

### Text the model sees (owner, 2026-12-03)
The parked `build-agent-instruction-layers` chunk must fit later without rework. Any new line the model sees is stored as data (a ref row or setting), next to the non-retryable code it belongs to. The "not available any more" line from section 4 is the first case. Assemble prompt text in the Harness's one prompt-building place, never as scattered string literals.

## Out of scope
- The dashboard health tile and scheduled environment checks come after the AP demo.
- Model-behaviour guesses (17.1b revision 3 handles columns).
- Any change to the Broker's checkout rules.

## Rules
- **Mockup approved first:** https://claude.ai/artifact/5mUjiNky5fkpfWSE4Xju3t (5 screens).
- **Migration:** the next free number at finish (0088 if 17.1b used none): `ref.ReadinessChecks`, the non-retryable flag, tenant setting rows, and the new `svc.*` permission seeded for the Runner/Gateway service account.
- **Security review is mandatory** because of the new Broker route, the presence information and the audit. QA reviews too.
- **Tests:** a real Broker presence on OwnerTest, a blocked run creates no orchestration and no LLM call, queue item re-queue, cache TTL, the Harness stops offering after a non-retryable refusal (callee and capability), and a leak test on messages.
- **At merge:** run the full AgentRunner suite with the side-port app stopped.
- **Docs and help:** platform-status, the implementation log, help pages (Runs, Workflow Studio, Promote) and audit.md.
- **Records:** no `Co-Authored-By` trailer and no AI mention in commits. Fixed test data only. OwnerTest only. Ports 77xx.

## Owner decisions (2026-12-03)
1. **Unreachable connection at run start:** it blocks the run.
2. **Caching:** only the connection check is cached (5 minutes, tenant setting). Every other check runs fresh each time.
3. **A blocked run has its own status, "Not Started".** It is a new row in `ref.RunStatusCodes` (`NotStarted`), not Failed with a reason.
   - It is terminal.
   - The runs list filter, the dashboard counts, failure alerts and queue item mapping must all handle it. A queue item for a Not Started run is re-queueable like a Failed one.
   - Check every place that switches on run status: the Console, the Gateway, run-status sync and the reporting views.
   - This supersedes the "Failed with reason NOT_STARTED" wording in section 2 and the mockup note.
