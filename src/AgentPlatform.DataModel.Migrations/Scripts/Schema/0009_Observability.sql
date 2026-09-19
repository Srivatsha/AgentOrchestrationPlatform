-- File: 0009_Observability.sql
-- The observability schema (data-model-specification.md §4.8): the
-- denormalized CostLedger aggregate (labeled per §5.2 - Arize/OTel spans
-- remain the source of truth for individual call traces). Runs last among the
-- schema scripts since it FKs into both execution.RunHistory and
-- tenancy.Tenants.

-- DENORMALIZED AGGREGATE - see §5.2. Rolled up from spans recorded in
-- Arize/OTel, not the source of truth for individual call traces.
CREATE TABLE observability.CostLedger (
    CostLedgerId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId             UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    TenantId          UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    Provider          NVARCHAR(50) NOT NULL,
    Model             NVARCHAR(100) NOT NULL,
    PromptTokens      INT NOT NULL,
    CompletionTokens  INT NOT NULL,
    CostUsd           DECIMAL(10,4) NOT NULL,
    RecordedAt        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_CostLedger_Tenant_Recorded (TenantId, RecordedAt),
    INDEX IX_CostLedger_Run (RunId)
);
GO
