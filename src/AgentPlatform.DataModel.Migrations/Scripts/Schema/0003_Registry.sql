-- File: 0003_Registry.sql
-- The registry schema (data-model-specification.md §4.2): workflow definitions,
-- their versions, environment promotion pointers and history, declared
-- credential scopes, and triggers. Runs after tenancy (FKs into
-- tenancy.Tenants/Users) and before execution (execution.RunHistory FKs into
-- registry.WorkflowVersions).
--
-- Note: registry.WorkflowVersions' own immutability trigger (the INSTEAD OF
-- UPDATE guard required by §6) is defined in 0010_Integrity_ImmutabilityTrigger.sql,
-- not here - it is a cross-cutting integrity rule kept in its own file so the
-- plain-DDL scripts stay easy to diff against the spec's DDL verbatim.

CREATE TABLE registry.WorkflowDefinitions (
    WorkflowId   UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    Name         NVARCHAR(200) NOT NULL,
    Description  NVARCHAR(1000) NULL,
    CreatedBy    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_WorkflowDefinitions_TenantName UNIQUE (TenantId, Name),
    INDEX IX_WorkflowDefinitions_Tenant (TenantId)
);

-- Immutable once Status leaves 'Draft' - enforced by trigger, see §6.
CREATE TABLE registry.WorkflowVersions (
    WorkflowVersionId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    WorkflowId         UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowDefinitions(WorkflowId),
    VersionNumber      INT NOT NULL,
    GraphDocument      NVARCHAR(MAX) NOT NULL,
    ContentHash        BINARY(32) NOT NULL,
    Status             NVARCHAR(20) NOT NULL REFERENCES ref.WorkflowVersionStatusCodes(StatusCode),
    AuthorId           UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt          DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_WorkflowVersions_WorkflowNumber UNIQUE (WorkflowId, VersionNumber),
    INDEX IX_WorkflowVersions_Workflow_Status (WorkflowId, Status)
);

-- Current promoted pointer per (workflow, environment) - one row, overwritten on promote/rollback.
CREATE TABLE registry.WorkflowPromotions (
    WorkflowId         UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowDefinitions(WorkflowId),
    Environment        NVARCHAR(20) NOT NULL REFERENCES ref.EnvironmentCodes(EnvironmentCode),
    PromotedVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowVersions(WorkflowVersionId),
    PromotedAt         DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (WorkflowId, Environment)
);

-- Append-only audit trail - never updated, only inserted. Current state lives in
-- WorkflowPromotions. UPDATE/DELETE are revoked from the application role in
-- 0011_SecurityGrants_AppRole.sql per §6.
CREATE TABLE registry.PromotionHistory (
    PromotionHistoryId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    WorkflowId          UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowDefinitions(WorkflowId),
    Environment         NVARCHAR(20) NOT NULL REFERENCES ref.EnvironmentCodes(EnvironmentCode),
    FromVersionId       UNIQUEIDENTIFIER NULL REFERENCES registry.WorkflowVersions(WorkflowVersionId),
    ToVersionId         UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowVersions(WorkflowVersionId),
    PerformedBy         UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    Action              NVARCHAR(10) NOT NULL CHECK (Action IN ('Promote', 'Rollback')),
    PerformedAt         DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_PromotionHistory_Workflow (WorkflowId, Environment, PerformedAt)
);

-- What credential scopes a given version is authorized to request - read by the
-- Credential Broker's policy check.
CREATE TABLE registry.CredentialScopeDeclarations (
    WorkflowVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowVersions(WorkflowVersionId),
    TargetType         NVARCHAR(50) NOT NULL,
    ScopeName          NVARCHAR(100) NOT NULL,
    PRIMARY KEY (WorkflowVersionId, TargetType, ScopeName)
);

CREATE TABLE registry.Triggers (
    TriggerId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    WorkflowId   UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowDefinitions(WorkflowId),
    TriggerType  NVARCHAR(30) NOT NULL, -- 'Cron' | 'Webhook' | 'FileArrival' | 'QueueMessage'
    ConfigJson   NVARCHAR(MAX) NOT NULL,
    IsEnabled    BIT NOT NULL DEFAULT 1,
    INDEX IX_Triggers_Workflow (WorkflowId)
);
GO
