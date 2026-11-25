---
name: build-test-stability
description: Tier 10 (speed) — fix the tests that fail only under machine load (SQL timeouts, deadlocks, lease and chain-lock waits) at the source, so full suites pass in one run and chunks stop re-running them.
---

# Build: Test Stability

## Order and depth
- Owner, 2026-11-20 (speed rules): "yes agree with all". Starts when one of the two heavy chunks running now finishes (at most two heavy chunks at once).
- Test-only chunk: **Backend Architect** plus **QA Engineer**; builder **Backend Dev** (Sonnet). No security review unless a production code change is needed. At most two revision cycles. Test database AgentPlatformOwnerTest only.

## Known offenders (from merge runs 2026-11-19 and 2026-11-20; each passed alone)
- AgentRunner: `RunStatusRecordingDtfTests` (class setup), `RelationalWizardEndToEndTests` (lab seeder connection timeout), `ConnectorCredentialDeliveryTests`, `ConnectorCredentialLabEndToEndTests`, `ExhaustedLoopIsNotRetriedDtfTests`, `WorkflowReplayTests`, `AgentInvokeGoldenPathTests` (replay), `RunHistoryContractTests` (task cancelled), `ConnectionTestCredentialTests`, `DraftCredentialedTestTests`; the test Broker build hitting a locked `obj` file.
- WebApiGateway: `RunStatusRepairIntegrationTests` (schema teardown timeouts), `WorkflowStudioCollaboration` audit test, `PlatformAuditSuccessPathHttpTests` and `PlatformHostAuditTests` (503 audit_unavailable: chain-lock wait under concurrent writers).
- AgentCatalog: the connection, relational and rate-limit classes (deadlocks and timeouts); WorkflowRegistry `PromotionServiceIntegrationTests` (depends on a Runner-registered HttpApi connector; must arrange its own registration).
- AgentToolkit `ShapeBombs_AreRefusedQuickly` (wall-clock bound); Console vitest `internalOperations` (timing).

## Deliverables
1. For each offender: find the cause (shared state, wall-clock bounds, missing arrangement, lock waits, teardown of shared schemas) and fix it in the test or its fixture; change production code only when the test exposed a real defect, and say so.
2. Tests arrange what they depend on (for example register the HttpApi connector) instead of relying on suite order.
3. Timeouts sized for a loaded machine where a timing bound is not the thing under test; a timing assertion that is the point of the test uses a generous, documented bound.
4. Two consecutive full runs of AgentRunner, WebApiGateway and AgentCatalog on AgentPlatformOwnerTest with zero failures, while one other suite runs alongside.

## Do not
- Do not delete or skip a test to make a suite pass; do not weaken an assertion's intent.
- Do not create, recreate or drop any database.
