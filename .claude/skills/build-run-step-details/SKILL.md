---
name: build-run-step-details
description: Tier 8.5 — serves each run step's own input, output, attempts, and LLM model, tokens and cost (redacted), and shows them in the run visualizer's step details drawer.
---

# Build: Run Step Details

## Tier & dependencies
- Tier: 8.5
- Depends on: `build-run-visualizer` (Approved, branch `feat/run-visualizer`, not yet merged), `build-permission-enforcement`, `build-run-status-sync`
- Blocks: nothing currently planned
- **Merge order (owner, 2026-11-11):** `feat/run-visualizer` and this chunk merge to `master` together, after this chunk is approved. So this chunk's branch starts from `feat/run-visualizer` with current `master` merged in.

## Source of truth
- Owner request, 2026-11-07 (run visualizer): step details include "input, output, attempts and errors, timing, approval decisions, and model, tokens and cost for agent steps".
- Owner decision, 2026-11-11: commission the backend work the visualizer's drawer reports as "not recorded".
- `planning/component-technical-specification.md` §§1, 7 and 19; spec §5.2 on `NodeExecutionLog` being a read projection.

## Current state (checked by the coordinator on master `281e310` plus `feat/run-visualizer` `dc19d38`)
- **Per-step input and result already exist in the DTF history.** `RunHistoryParser` (`src/WebApiGateway/AgentPlatform.WebApiGateway.Application/Services/RunHistoryParser.cs`) reads each `TaskScheduled` event, whose `Input` is the `NodeContext` (it includes the input payload and `PreviousOutputPayloadJson`), and each `TaskCompleted`, whose `Result` is the `NodeResult` (with `OutputPayloadJson`, `OutputSummary` and errors). Today it keeps only the summary and errors in `RunNodeStep` (`Application/Models/RunTimeline.cs`). `FindPreviousOutput` already pulls a payload out of history for the approval dialog, which is the pattern to follow.
- **Attempts already exist in the history.** Retries are an explicit loop in `WorkflowOrchestration.ControlFlow.cs` (`ExecuteWithPolicyAsync`). Each attempt is its own `NodeExecutionActivity` task with `NodeContext.Attempt` and `MaxAttempts` set. A context recorded before those fields existed deserializes them as 0 (see `NodeContextBackCompatTests`), so treat 0 as "attempt 1 of unknown".
- **LLM usage has no node link.** `observability.CostLedger` (migration 0009, `RunId` nullable since 0019) has `RunId`, `TenantId`, `Provider`, `Model`, `PromptTokens`, `CompletionTokens`, `CostUsd` and `RecordedAt`, but no node column. The LLM Gateway's `LlmRequest` does carry `NodeId`, a `Guid` that the Runner derives in `AgentRunner.Infrastructure/ExternalServices/LlmGatewayClientAdapter.cs` (`DeriveDeterministicNodeGuid`, an MD5 hash of the graph node id string). `CostLedgerRecord`, `CostLedgerDbContext` and `EfTenantTokenBudgetGuard` in `LlmGateway.Infrastructure/Persistence` write the row.
- **Redaction.** Run payloads served by the Gateway pass through `IRunPayloadRedactor`, which wraps the shared `IRedactionFilter`. It redacts by key, runs before the 8,000-character cut, and fails closed. The known gap is that it misses `Bearer <token>` with a space.
- **Console drawer.** `frontend/console/src/features/runs/RunStepDrawer.tsx` (on `feat/run-visualizer`) shows "not recorded" for per-step input and output, attempts, and model, tokens and cost.
- **The timeline is polled.** `GET /api/v1/runs/{runId}/timeline` is fetched every few seconds while a run is live, so it must not grow by whole payloads.

## Deliverables
- [ ] **Step details endpoint:** `GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N` under `CanReadRun` (`runs.view`), tenant-scoped exactly like the timeline. Another tenant's run, or an unknown run, node or visit, all return the same 404. It returns:
  - `input`: the step's input payload as the node received it, redacted, cut at 8,000 characters with `inputTruncated`;
  - `output`: the step's output payload, redacted and cut the same way, with `outputTruncated`;
  - `attempts`: one entry per attempt, with the attempt number, start, end, outcome and error category and message;
  - `usage`: the LLM calls recorded for this step (model, provider, prompt tokens, completion tokens, cost in USD), plus totals, or `null` when none were recorded. The response must tell "this step made no LLM calls" apart from "usage was not recorded" (rows from before this chunk, or a run started before it).
- [ ] **Parser:** extend `RunHistoryParser` with a function that extracts one step's payloads and attempts from history, reusing its existing event handling. Keep `RunNodeStep` and the timeline response the same size: no payloads in the timeline.
- [ ] **Node link for usage:** migration `0035` (take the next free number when you finish) adds a nullable node column to `observability.CostLedger`, with an index on (`RunId`, node column). Additive only: no backfill and no change to existing rows. The LLM Gateway writes `LlmRequest.NodeId` into it.
- [ ] **One node-key function:** the node-id-to-Guid derivation lives in one place that both the Runner adapter and the Gateway use. A test pins a known node id to its expected Guid, so the two can never drift. Do not copy the algorithm.
- [ ] **Usage per visit:** when a node runs more than once in a run (loops, for-each), split its usage rows by visit using the visit's start and end times. Document the rule in the code.
- [ ] **Redaction:** every payload passes through `IRunPayloadRedactor` before the cut, failing closed. Fix the `Bearer <token>` gap in the shared filter, with tests, because per-step HTTP payloads are where it shows up.
- [ ] **Console drawer:** `RunStepDrawer` fetches step details when a step is opened (not on every poll; re-fetch only while that step is still running). It shows input and output with the shared `JsonView`, a "shortened" notice when cut, an attempts list ("Attempt 2 of 3"), and a usage block with model, tokens and cost. It says "Not recorded for this run" only when the server says so. Loading, error, 403 and 404 states are handled.
- [ ] **Docs:** the help page `frontend/console/src/features/help/content/runs.md` describes the new step details. Status-doc blocks go in the report, not on the branch.

## Definition of done
- Gateway integration tests on a real database (set `AGENTPLATFORM_TEST_DATABASE`):
  - payloads come from a real run's history;
  - redaction (key-based, the `Bearer` case, fail closed) and the 8,000-character cut;
  - attempts for a node that retried;
  - usage split by visit;
  - "no LLM calls" versus "not recorded";
  - the cross-tenant and unknown-step 404s are identical;
  - the route appears in `GatewayRouteEnumerationTests` with its policy.
- LLM Gateway test: a ledger row carries the node key. Migration test: `0035` applies on a seeded database and leaves existing rows unchanged.
- Console tests: the drawer fetches on open, shows payloads, the shortened notice, attempts, usage, and each empty and error state. The full Console suite passes (`npx vitest run --root .` from `frontend/console`) and so does `npm run build`.
- Full Gateway, LLM Gateway and Agent Runner suites pass.
- **Security review (security-agent, mandatory):** this chunk puts more run data on screen, so a security reviewer signs off on redaction, tenancy, size caps and what the drawer can show.

## Do not
- Do not change orchestration code or the `NodeContext`/`NodeResult` shapes. Everything comes from history that is already recorded, so replay is untouched. If something truly needs an orchestration change, stop and report it.
- Do not add payloads to the timeline response, or to anything polled.
- Do not write to or read from `execution.NodeExecutionLog` (spec §5.2: it is a projection that is not populated).
- Do not offer an unredacted or "show raw" view.
- Do not backfill `CostLedger`.

## Isolation
- Branch `feat/run-step-details`, created from `feat/run-visualizer`, then merge current `master` into it before starting. Worktree `C:\wt\steps`. Database `AgentPlatformSteps`. Ports 77xx.
- Follow the isolation recipe in `CLAUDE.md`, including `MSBUILDDISABLENODEREUSE=1` and `dotnet build-server shutdown` at the end.
