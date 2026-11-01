-- File: 0019_Observability_CostLedgerRunIdNullable.sql
-- Real bug found 2026-10-31, once a real Anthropic API key and billing were configured for the
-- first time in this environment and a Workflow Studio chat call finally reached this far: every
-- authoring-time chat call (WorkflowStudioChatController.cs) synthesizes RunId = Guid.NewGuid()
-- since there is no real workflow run during authoring - but observability.CostLedger.RunId was a
-- NOT NULL FOREIGN KEY into execution.RunHistory, so every real, successful LLM call from Workflow
-- Studio's chat failed at the cost-recording step with a foreign-key violation
-- (FK__CostLedge__RunId__7B264821), even though the actual provider call itself had already
-- succeeded. This was never caught earlier because every prior verification pass failed before
-- reaching this step (no key configured, then no billing credit) - this is the first time the
-- pipeline ran far enough to hit it.
--
-- Fix: RunId becomes nullable. A NULL RunId is honest ("this call has no real run"), not a second
-- synthesized fake identity pretending to be one - see LlmRequest.cs's and
-- WorkflowStudioChatController.cs's own updated headers. The FK constraint itself needs no change:
-- SQL Server's FOREIGN KEY semantics already permit NULL (simply not checked against the
-- referenced table), so this is a single ALTER COLUMN, not a constraint rebuild.

ALTER TABLE observability.CostLedger ALTER COLUMN RunId UNIQUEIDENTIFIER NULL;
GO
