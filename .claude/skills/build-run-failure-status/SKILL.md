---
name: build-run-failure-status
description: Queue step 15 - a failed step stops the run and the run is recorded Failed with the failed step and reason; explicit exceptions are an on-error path and a per-step "Continue if this step fails" option.
---

# Build: Run failure status (a failed step stops the run)

## Tier & dependencies
- Queue step 15 (owner 2026-11-26)
- Depends on (all Post-Completion: Approved): `build-agent-runner-executor`, `build-run-operations`, `build-run-status-sync`, `build-queue-operations`, `build-execution-console`, `build-platform-dashboard`
- Runs in parallel with step 13 (queue dispatch, worktree C:\wt\qd). Both touch the Runner; keep the diff focused. Step 13 merges first or second; the second to merge integrates the first.

## Source of truth
- `planning/component-technical-specification.md` sections 7 (orchestration), 22 and 23
- `docs/platform-status.md` (runs, run status sync, queue consumer, dashboard)
- Code: `src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/Orchestration/` (`WorkflowOrchestration.cs`, `WorkflowOrchestration.ControlFlow.cs`, `RunEndClassifier.cs`, `RecordRunEndActivity.cs`, `WorkflowRunInput.cs`, `WorkflowRunOutput.cs`), `Application/Services/EdgeConditionEvaluatorService.cs`, `Application/NodeTypes/NodeTypeDescriptorCatalog.cs`, the Gateway's `DurableTaskWorkflowRunDispatcher.MapStatus`, `SqlRunStatusRecorder`, the queue consumer.

## Problem
Today a failed final node with no retry and no on-error path records `Completed` with `Succeeded=false` (pinned by `RunStatusRecordingDtfTests`). Worse, a failed step followed by an Always edge carries on: on 2026-11-27 run C0EF39F5 (Email Workflow) failed at "Read table", an Always edge then ran "For Each", and the run still read Completed. Owners read a failed run as a good one.

## Decisions (made in this brief; record them in docs/platform-status.md and the help pages)
1. A step FAILS when its result has Status Failed with an ErrorCategory (a real failure, including a binding error, a connector error, retries exhausted, a failed sub-workflow, a failed fork, a for-each body that failed). A decision node's "no" answer and a rejection-style terminal are NOT failures: they route as the Failed outcome with no ErrorCategory. Discriminate on the result, never on routing outcome alone.
2. Unhandled failure stops the walk: no later step runs, and the run is recorded `Failed` with the failed step id, step name, and reason. "Unhandled" means: no OnFailure edge from that step AND "Continue if this step fails" is off.
3. A step with an OnFailure edge: the failure is handled; the walk follows the OnFailure path as today. Nothing else about edge precedence changes (check today's behaviour when a step has both OnFailure and Always edges and keep it; document it).
4. An Always edge means "after success or after a handled failure". It never carries the walk past an unhandled failure. So Read table fails, Always to For Each: the run stops Failed at Read table.
5. New per-step property `continueOnFailure` (bool, absent or false = off). When on, a failure of that step is treated as handled: it is still recorded as a failed step in the run's step log, and the walk continues along its Always edges (not OnSuccess, which means success). If it has an OnFailure edge that edge wins as today. If it has no eligible edge the run ends Completed. Offered on action-type steps only (steps that do work and can fail: tool/action, agent, connector read, notification, sub-workflow call; builder lists the exact node types from NodeTypeDescriptorCatalog, excluding decision, start, terminal, transform-only, join, wait). The descriptor must match Studio exactly; regenerate the Studio node-types fixture if the descriptor changes.
6. A terminal node configured to end Failed (author's explicit failure) records the run `Failed`, reason = its summary, EXCEPT an approval rejection which stays `Cancelled` exactly as today (RunEndClassifier). Cancelled always beats Failed. Flag this to the owner in the report as a behaviour change.
7. Sub-workflows: a child whose own walk stops on an unhandled failure returns Succeeded=false to the parent; in the parent that is a node failure (OnFailure edge, or continueOnFailure, or stop). The child inherits the flag. Fork: a failed branch fails the fork as today; the fork then follows its OnFailure edge or stops the run Failed. For-each: an iteration failure fails the loop as today; apply the same rule at the loop node.
8. Use the existing `RecordedRunStatus.Failed` / `execution.RunHistory.Status = 'Failed'`. Do not add a ninth status.

## Scope and deliverables
- [ ] Orchestration change, versioned and replay-safe: the new behaviour is gated by a new input flag on `WorkflowRunInput` (follow the existing `CancellationAware` / `RunStatusAware` pattern: default false = old behaviour for runs already in flight, set true by the Gateway dispatcher and the queue consumer's dispatch for every run started after this change). Do not change the orchestration's decisions for a flag-false history. Deterministic: no I/O, clocks or randomness in the walk; any new data goes through activities.
- [ ] `WorkflowRunOutput` carries the failure (failed node id, name, reason, category) as new optional fields with defaults, so old stored outputs still deserialize. The run's end record writes `Status=Failed` plus `execution.RunOutputs` ErrorCategory and ErrorDetail (check the existing columns first; add a migration only if a column is truly missing, take the next free number when you finish, last on master is 0074, step 13 may also add one). The ErrorDetail goes to a stored, user-visible output: keep it to the step's own message, no secrets, no stack traces (reuse the existing redaction used for step errors).
- [ ] Gateway: the live run read (`DurableTaskWorkflowRunDispatcher.MapStatus` and the run detail/timeline) agrees with RunHistory: a run that stopped on failure reads Failed in the list, the detail and the dashboard; the run detail exposes failedStepId, failedStepName and failureReason (additive fields).
- [ ] Run list filter by Failed, dashboard failed counts and queue-item outcomes agree (a Failed run fails its queue item through the queue consumer; item failure reason carries the run's failure reason).
- [ ] Audit: nothing new is a security action, but a run ending Failed keeps whatever run-end audit/log record exists today.
- [ ] Run page header (Console): when a run is Failed, one line under the status showing the failed step and the reason. Studio: a "Continue if this step fails" checkbox (off by default) in the property panel of the step types in decision 5, with help text. These two UI changes are in scope without a mockup; anything larger (new panels, redesigned timeline, new pages) is NOT: describe it and stop.
- [ ] Update `docs/platform-status.md` (runs, run status sync, queue consumer, dashboard sections: new behaviour, the decisions above, known limits), add an entry to `docs/implementation-log.md` marked "not yet merged", and update the help pages for runs and Studio under `frontend/console/src/features/help/content/`.

## Definition of done
- [ ] RunStatusRecordingDtfTests updated: the failing-final-node case now records Failed with the step and reason; a case with flag false still records Completed (old behaviour pinned).
- [ ] Tests (real orchestration on DTF, OwnerTest, existing fixtures; tests must NOT create tenants or users, use the fixed ones): first step fails on a binding error -> Failed; step fails then Always edge -> run stops, later step did not run, Failed; step fails with OnFailure edge -> follows it, run Completed; continueOnFailure on a failing step -> next Always step runs, step logged as failed, run Completed; continueOnFailure with no eligible edge -> Completed; decision "no" answer -> NOT a failure, run Completed; terminal Failed -> Failed; approval rejection -> still Cancelled; cancel during a failing run -> Cancelled; sub-workflow failure, fork branch failure, for-each iteration failure each follow decision 7.
- [ ] Replay tests: a history recorded with the flag false replays unchanged under the new code; a history recorded with the flag true replays to the same Failed result after a worker restart; a replay with a failing step in the middle of a for-each.
- [ ] Every real implementation touched (recorder, MapStatus, queue consumer outcome) has a test exercising the real class, not only a fake.
- [ ] Queue consumer test: Failed run -> item Failed with the reason; Completed run -> item Completed (unchanged).
- [ ] Descriptor test: `continueOnFailure` appears on exactly the node types of decision 5; Studio fixture regenerated and the Studio descriptor-parity test passes.
- [ ] Console: `npm run build` and full `npx vitest run` pass (VITEST_MAX_WORKERS=2), tests for the header line and the checkbox.
- [ ] Documentation convention met on every touched file (header comment, doc comment on every method, Steps for logic). NLog only. Domain/Application/Infrastructure project reference graph unchanged.

## Do not
- Do not add a run status, and do not change what Cancelled means.
- Do not make an existing in-flight (flag false) run behave differently.
- Do not put I/O, time or randomness in the orchestration walk.
- Do not touch the Registry's graph validation or the OnFailure edge semantics beyond decision 3.
- Do not trust a client-supplied tenant or user; no new trust boundary is introduced.
- Do not create tenants, users or databases in tests. Only AgentPlatformOwnerTest. Never ports 5000, 5173-5180, 8443, 8843.
- Do not run the full AgentRunner suite (the coordinator runs it at merge); run the classes you touch plus the RunStatus, replay, queue consumer and control-flow classes.
- Do not edit `.claude/build-status.md` or `.claude/agent-roster.json`. No push, no merge. Commit plain messages with no AI or model mention and no Co-Authored-By.
