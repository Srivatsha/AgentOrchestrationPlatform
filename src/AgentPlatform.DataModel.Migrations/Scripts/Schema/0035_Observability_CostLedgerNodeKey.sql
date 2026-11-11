-- File: 0035_Observability_CostLedgerNodeKey.sql
-- build-run-step-details (Tier 8.5). observability.CostLedger records every LLM call a run makes but
-- not which workflow node made it, so the run visualizer's step details drawer could not show a
-- step's own model, tokens and cost. NodeKey is that link: the LLM Gateway writes
-- LlmRequest.NodeId (AgentPlatform.LlmGateway.Domain.NodeKey.FromNodeId of the graph node id, the one
-- shared derivation both the Agent Runner and the Web API Gateway use) into it.
--
-- Additive only. The column is nullable and there is deliberately NO backfill: a row written before
-- this script has no node, and the Gateway reports such a run's usage as "not recorded" rather than
-- guessing. No existing row, column or constraint changes.
--
-- The index serves the one lookup the step details endpoint makes: the rows of one run for one node.

ALTER TABLE observability.CostLedger ADD NodeKey UNIQUEIDENTIFIER NULL;
GO

CREATE INDEX IX_CostLedger_Run_NodeKey ON observability.CostLedger (RunId, NodeKey);
GO
