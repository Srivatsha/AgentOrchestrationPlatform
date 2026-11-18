-- File: 0004_Execution.sql
-- The execution schema (data-model-specification.md §4.3): the thin RunHistory
-- pointer row correlating to Durable Task Framework's own instance-store
-- tables, its split-off input/output payloads, and the denormalized
-- NodeExecutionLog read projection (labeled per §5.2 - DTF's own history
-- remains the source of truth for replay). Runs after registry (FKs into
-- registry.WorkflowVersions/Triggers) and before hitl/security/knowledge/
-- observability (all FK into execution.RunHistory).

-- Thin pointer row. Full replay-safe history is owned by Durable Task Framework's
-- own instance-store tables (DurableTask.SqlServer) - this row correlates the two.
CREATE TABLE execution.RunHistory (
    RunId              UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId           UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    WorkflowVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowVersions(WorkflowVersionId),
    TriggerId          UNIQUEIDENTIFIER NULL REFERENCES registry.Triggers(TriggerId),
    Status             NVARCHAR(20) NOT NULL REFERENCES ref.RunStatusCodes(StatusCode),
    DtfInstanceId      NVARCHAR(100) NOT NULL,
    StartedAt          DATETIME2 NULL,
    CompletedAt        DATETIME2 NULL,
    CONSTRAINT UQ_RunHistory_DtfInstance UNIQUE (DtfInstanceId),
    INDEX IX_RunHistory_Tenant_Status (TenantId, Status),
    INDEX IX_RunHistory_WorkflowVersion (WorkflowVersionId)
);

-- Split from RunHistory: input payloads can be large and are written once,
-- read rarely - keeping them off the frequently-scanned status row is a
-- deliberate vertical partition, not a normalization requirement.
CREATE TABLE execution.RunInputs (
    RunId             UNIQUEIDENTIFIER PRIMARY KEY REFERENCES execution.RunHistory(RunId),
    InputPayloadJson  NVARCHAR(MAX) NOT NULL
);

CREATE TABLE execution.RunOutputs (
    RunId              UNIQUEIDENTIFIER PRIMARY KEY REFERENCES execution.RunHistory(RunId),
    OutputPayloadJson  NVARCHAR(MAX) NULL,
    ErrorCategory      NVARCHAR(50) NULL, -- Transient | ToolFailure | CredentialFailure | BusinessLogicFailure
    ErrorDetail        NVARCHAR(MAX) NULL
);

-- DENORMALIZED READ PROJECTION - see §5.2. Rebuilt from DTF's own history;
-- never treated as authoritative for replay.
CREATE TABLE execution.NodeExecutionLog (
    NodeExecutionId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId            UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    NodeId           NVARCHAR(100) NOT NULL,
    NodeType         NVARCHAR(100) NOT NULL,
    Status           NVARCHAR(20) NOT NULL,
    StartedAt        DATETIME2 NOT NULL,
    CompletedAt      DATETIME2 NULL,
    INDEX IX_NodeExecutionLog_Run (RunId),
    INDEX IX_NodeExecutionLog_TypeStatus (NodeType, Status)
);
GO
