-- File: 0087_Ref_AgentKindLabels.sql
-- build-agents-as-tools (queue step 17.1b, owner decision 2026-12-03): the screen names of the agent kinds. The kind codes (Reasoning, Deterministic, External) stay internal and
-- unchanged; screens show only these labels, and never the word "Reasoning".
--
-- Objects changed
--   ref.AgentKinds.ShortLabel   NVARCHAR(30) NOT NULL, named default N'' (filled below). The chip label used in lists, filters and the run page.
--   ref.AgentKinds.Label        Rewritten as the full name used in the create dialog and help:
--                                 Reasoning      chip "AI"             full name "In-house AI agent"
--                                 Deterministic  chip "Deterministic"  full name "In-house deterministic agent" (still not available; hidden by screens while IsAvailable = 0)
--                                 External       chip "External"       full name "External agent"
--
-- Additive and idempotent: the column is added only when missing; the updates set fixed values by code. No code reads ShortLabel yet (the 17.1b-2 screens will).
-- Rollback: ALTER TABLE ref.AgentKinds DROP CONSTRAINT DF_AgentKinds_ShortLabel; DROP COLUMN ShortLabel; and restore the 0086 labels.

SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'ref.AgentKinds', N'ShortLabel') IS NULL
    ALTER TABLE ref.AgentKinds ADD ShortLabel NVARCHAR(30) NOT NULL CONSTRAINT DF_AgentKinds_ShortLabel DEFAULT N'';
GO

UPDATE ref.AgentKinds SET ShortLabel = N'AI',            Label = N'In-house AI agent'            WHERE KindCode = N'Reasoning';
UPDATE ref.AgentKinds SET ShortLabel = N'Deterministic', Label = N'In-house deterministic agent' WHERE KindCode = N'Deterministic';
UPDATE ref.AgentKinds SET ShortLabel = N'External',      Label = N'External agent'               WHERE KindCode = N'External';
GO
