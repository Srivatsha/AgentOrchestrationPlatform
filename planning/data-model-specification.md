# Agentic Orchestration Platform — Data Model Specification

**Status:** Draft v1.0
**Companions:** `component-technical-specification.md` (interfaces this schema backs), `orchestration-platform-blueprint.html`, `platform-flow-atlas.html`
**Engine:** SQL Server. Normalized to 3NF by default; every deliberate denormalization is called out explicitly rather than left implicit.

---

## 1. Design principles

**One schema (namespace) per bounded context, one owning service per table.** This is the schema-level expression of the SRP argument made in the component spec — a table's owning service is the only thing that ever writes to it. Every other consumer reads through a view or an API, never a direct write.

**Surrogate keys everywhere, natural keys as `UNIQUE` constraints.** Every table uses a `UNIQUEIDENTIFIER` primary key rather than a composite natural key. This sidesteps the classic 2NF/3NF traps that come from composite primary keys (partial and transitive dependency on part of the key) and keeps foreign keys stable if a natural attribute (e.g. a workflow's display name) is later renamed.

**Categorical values are foreign keys to reference tables, never free-text or magic strings.** Status columns (`RunStatus`, `ApprovalStatus`, `WorkflowVersionStatus`, credential decisions) are `FK` references into small `ref.*` lookup tables rather than `CHECK`-constrained strings. This buys two things a `CHECK` constraint can't: referential integrity enforced the same way as any other relationship, and room to attach metadata to a status itself (e.g. `IsTerminal BIT` on a run-status row) instead of scattering that knowledge through application code.

**Large or binary content is never stored in a relational row — only a pointer to it.** Session recordings, screenshots, and file artifacts live in the Object Store; SQL Server holds a `StoragePath` and metadata row. This is the same normalization instinct as splitting repeating groups into their own table, applied to blobs instead of columns.

**Read-optimized projections are labeled, not hidden.** `execution.NodeExecutionLog` and `observability.CostLedger` are intentionally denormalized read projections — the former off Durable Task Framework's own event-sourced history, the latter off telemetry recorded in Arize/OTel. Both are called out explicitly in §5 so no one mistakes them for the source of truth.

---

## 2. Schema map

| Schema | Owning service | Purpose |
|---|---|---|
| `ref` | Shared (seed data only, no service writes at runtime) | Lookup tables for categorical values |
| `tenancy` | Multi-Tenancy library / Web API | Tenants, users, role assignment, quotas |
| `registry` | Workflow Registry & Scheduler | Workflow definitions, versions, promotion, triggers |
| `execution` | Agent Runner / Web API dispatch | Run pointers, inputs/outputs, node execution projection |
| `hitl` | Approvals / HITL Service | Approval tasks, notifications, SLA escalation |
| `security` | Credential Broker | Credential issuance audit, session recording index |
| `knowledge` | Data & Knowledge layer | Knowledge bundle registry, run artifact pointers |
| `connectors` | Agent Toolkit | Connector registry and declared capabilities |
| `observability` | Observability library | Cost/token ledger for billing and budget enforcement |
| `projects` | Projects Service | Project grouping and membership (added 2026-10-02) |
| `queues` | Work Queues Service | Transactional work-item queues (added 2026-10-02) |
| `assets` | Assets Service | Typed config values; credential-type rows are pointers only (added 2026-10-02) |
| `agents` | Agent Catalog | Reusable versioned Agent and Tool definitions; pointers to credentials, never secrets (added 2026-11-08, §4.2 below) |

`tenancy` additionally gains `Permissions`/`RolePermissions` (added 2026-10-02, §4.1 below) —
still owned by the same Multi-Tenancy/Web API service, not a new schema.

---

## 3. Entity-relationship diagrams

### 3.1 Tenancy & RBAC

```mermaid
erDiagram
    TENANTS ||--o{ TENANT_USERS : has
    USERS ||--o{ TENANT_USERS : "member of"
    TENANTS ||--o{ TENANT_USER_ROLES : scopes
    USERS ||--o{ TENANT_USER_ROLES : "assigned to"
    ROLES ||--o{ TENANT_USER_ROLES : grants
    TENANTS ||--|| TENANT_QUOTAS : configures

    TENANTS {
        uniqueidentifier TenantId PK
        nvarchar Name UK
        nvarchar DataResidencyRegion
        datetime2 CreatedAt
    }
    USERS {
        uniqueidentifier UserId PK
        nvarchar Email UK
        nvarchar IdentityProviderSubject UK
        nvarchar DisplayName
        datetime2 CreatedAt
    }
    TENANT_USERS {
        uniqueidentifier TenantId PK_FK
        uniqueidentifier UserId PK_FK
        datetime2 JoinedAt
    }
    ROLES {
        uniqueidentifier RoleId PK
        nvarchar Name UK
    }
    TENANT_USER_ROLES {
        uniqueidentifier TenantId PK_FK
        uniqueidentifier UserId PK_FK
        uniqueidentifier RoleId PK_FK
    }
    TENANT_QUOTAS {
        uniqueidentifier TenantId PK_FK
        int MaxActiveRuns
        bigint MaxTokensPerDay
        int MaxCredentialLeasesPerHour
    }
```

### 3.2 Registry, versioning & promotion

```mermaid
erDiagram
    TENANTS ||--o{ WORKFLOW_DEFINITIONS : owns
    USERS ||--o{ WORKFLOW_VERSIONS : authors
    WORKFLOW_DEFINITIONS ||--o{ WORKFLOW_VERSIONS : has
    WORKFLOW_VERSIONS ||--o{ WORKFLOW_PROMOTIONS : "current in env"
    WORKFLOW_VERSIONS ||--o{ PROMOTION_HISTORY : "recorded as"
    USERS ||--o{ PROMOTION_HISTORY : performs
    WORKFLOW_VERSIONS ||--o{ CREDENTIAL_SCOPE_DECLARATIONS : declares
    WORKFLOW_DEFINITIONS ||--o{ TRIGGERS : has

    WORKFLOW_DEFINITIONS {
        uniqueidentifier WorkflowId PK
        uniqueidentifier TenantId FK
        nvarchar Name
        nvarchar Description
        uniqueidentifier CreatedBy FK
        datetime2 CreatedAt
    }
    WORKFLOW_VERSIONS {
        uniqueidentifier WorkflowVersionId PK
        uniqueidentifier WorkflowId FK
        int VersionNumber UK
        nvarchar GraphDocument
        binary ContentHash
        nvarchar Status FK
        uniqueidentifier AuthorId FK
        datetime2 CreatedAt
    }
    WORKFLOW_PROMOTIONS {
        uniqueidentifier WorkflowId PK_FK
        nvarchar Environment PK_FK
        uniqueidentifier PromotedVersionId FK
        datetime2 PromotedAt
    }
    PROMOTION_HISTORY {
        uniqueidentifier PromotionHistoryId PK
        uniqueidentifier WorkflowId FK
        nvarchar Environment FK
        uniqueidentifier FromVersionId FK
        uniqueidentifier ToVersionId FK
        uniqueidentifier PerformedBy FK
        nvarchar Action
        datetime2 PerformedAt
    }
    CREDENTIAL_SCOPE_DECLARATIONS {
        uniqueidentifier WorkflowVersionId PK_FK
        nvarchar TargetType PK
        nvarchar ScopeName PK
    }
    TRIGGERS {
        uniqueidentifier TriggerId PK
        uniqueidentifier WorkflowId FK
        nvarchar TriggerType
        nvarchar ConfigJson
        bit IsEnabled
    }
```

### 3.3 Execution & human-in-the-loop

```mermaid
erDiagram
    WORKFLOW_VERSIONS ||--o{ RUN_HISTORY : "executed as"
    TENANTS ||--o{ RUN_HISTORY : scopes
    TRIGGERS |o--o{ RUN_HISTORY : starts
    RUN_HISTORY ||--|| RUN_INPUTS : has
    RUN_HISTORY ||--o| RUN_OUTPUTS : produces
    RUN_HISTORY ||--o{ NODE_EXECUTION_LOG : contains
    RUN_HISTORY ||--o{ APPROVAL_TASKS : raises
    USERS ||--o{ APPROVAL_TASKS : resolves
    APPROVAL_TASKS ||--o{ NOTIFICATION_LOG : sends
    APPROVAL_TASKS ||--o{ SLA_ESCALATIONS : "may trigger"

    RUN_HISTORY {
        uniqueidentifier RunId PK
        uniqueidentifier TenantId FK
        uniqueidentifier WorkflowVersionId FK
        uniqueidentifier TriggerId FK
        nvarchar Status FK
        nvarchar DtfInstanceId UK
        datetime2 StartedAt
        datetime2 CompletedAt
    }
    RUN_INPUTS {
        uniqueidentifier RunId PK_FK
        nvarchar InputPayloadJson
    }
    RUN_OUTPUTS {
        uniqueidentifier RunId PK_FK
        nvarchar OutputPayloadJson
        nvarchar ErrorCategory
        nvarchar ErrorDetail
    }
    NODE_EXECUTION_LOG {
        uniqueidentifier NodeExecutionId PK
        uniqueidentifier RunId FK
        nvarchar NodeId
        nvarchar NodeType
        nvarchar Status
        datetime2 StartedAt
        datetime2 CompletedAt
    }
    APPROVAL_TASKS {
        uniqueidentifier ApprovalTaskId PK
        uniqueidentifier RunId FK
        nvarchar NodeId
        nvarchar Status FK
        nvarchar AssigneeRule
        datetime2 SlaDeadline
        uniqueidentifier ResolvedBy FK
        nvarchar Decision
        datetime2 ResolvedAt
    }
    NOTIFICATION_LOG {
        uniqueidentifier NotificationId PK
        uniqueidentifier ApprovalTaskId FK
        nvarchar Channel
        nvarchar SentTo
        datetime2 SentAt
        nvarchar DeliveryStatus
    }
    SLA_ESCALATIONS {
        uniqueidentifier EscalationId PK
        uniqueidentifier ApprovalTaskId FK
        uniqueidentifier EscalatedTo FK
        datetime2 EscalatedAt
    }
```

### 3.4 Security, knowledge, connectors & cost

```mermaid
erDiagram
    RUN_HISTORY ||--o{ CREDENTIAL_AUDIT_LOG : generates
    RUN_HISTORY ||--o{ SESSION_RECORDING_INDEX : records
    RUN_HISTORY ||--o{ RUN_ARTIFACTS : produces
    TENANTS |o--o{ KNOWLEDGE_BUNDLES : "may own"
    CONNECTOR_REGISTRY ||--o{ CONNECTOR_CAPABILITIES : declares
    RUN_HISTORY ||--o{ COST_LEDGER : accrues
    TENANTS ||--o{ COST_LEDGER : "billed to"

    CREDENTIAL_AUDIT_LOG {
        uniqueidentifier AuditId PK
        uniqueidentifier RunId FK
        nvarchar TargetType
        nvarchar ScopeName
        nvarchar Decision FK
        nvarchar Reason
        datetime2 IssuedAt
        datetime2 ExpiresAt
        datetime2 RevokedAt
    }
    SESSION_RECORDING_INDEX {
        uniqueidentifier SessionRecordingId PK
        uniqueidentifier RunId FK
        nvarchar NodeId
        nvarchar TargetType
        nvarchar StoragePath
        datetime2 StartedAt
        datetime2 EndedAt
    }
    RUN_ARTIFACTS {
        uniqueidentifier ArtifactId PK
        uniqueidentifier RunId FK
        nvarchar NodeId
        nvarchar ArtifactType
        nvarchar StoragePath
        datetime2 CreatedAt
    }
    KNOWLEDGE_BUNDLES {
        uniqueidentifier BundleId PK
        uniqueidentifier TenantId FK
        nvarchar Name
        nvarchar SourceUri
        nvarchar Format
        nvarchar Version
        datetime2 RegisteredAt
    }
    CONNECTOR_REGISTRY {
        uniqueidentifier ConnectorId PK
        nvarchar ConnectorType UK
        nvarchar DisplayName
        nvarchar Version
    }
    CONNECTOR_CAPABILITIES {
        uniqueidentifier ConnectorId PK_FK
        nvarchar Capability PK
    }
    COST_LEDGER {
        uniqueidentifier CostLedgerId PK
        uniqueidentifier RunId FK
        uniqueidentifier TenantId FK
        nvarchar Provider
        nvarchar Model
        int PromptTokens
        int CompletionTokens
        decimal CostUsd
        datetime2 RecordedAt
    }
```

---

## 4. Full DDL

### 4.0 Schemas and reference tables

```sql
CREATE SCHEMA ref;
CREATE SCHEMA tenancy;
CREATE SCHEMA registry;
CREATE SCHEMA execution;
CREATE SCHEMA hitl;
CREATE SCHEMA security;
CREATE SCHEMA knowledge;
CREATE SCHEMA connectors;
CREATE SCHEMA observability;
GO

-- Categorical values as data, not magic strings — see design principle in §1.
CREATE TABLE ref.RunStatusCodes (
    StatusCode   NVARCHAR(20) PRIMARY KEY,
    Description  NVARCHAR(100) NOT NULL,
    IsTerminal   BIT NOT NULL DEFAULT 0
);
INSERT INTO ref.RunStatusCodes (StatusCode, Description, IsTerminal) VALUES
    ('Queued',      'Accepted, waiting for dispatch',        0),
    ('Dispatched',  'Handed to the event bus',                0),
    ('Running',     'A Runner is actively executing it',      0),
    ('Paused',      'Suspended on a human-approval wait',     0),
    ('Retrying',    'Suspended after a transient failure',    0),
    ('Completed',   'Reached a terminal success node',        1),
    ('Failed',      'Reached a terminal failure state',       1),
    ('Cancelled',   'Terminated by an operator or rejection', 1);

CREATE TABLE ref.ApprovalStatusCodes (
    StatusCode  NVARCHAR(20) PRIMARY KEY,
    Description NVARCHAR(100) NOT NULL
);
INSERT INTO ref.ApprovalStatusCodes VALUES
    ('Pending',   'Awaiting a human decision'),
    ('Resolved',  'A decision has been recorded'),
    ('Cancelled', 'Closed because its run was cancelled');   -- added by build-run-operations (migration 0030)

CREATE TABLE ref.WorkflowVersionStatusCodes (
    StatusCode  NVARCHAR(20) PRIMARY KEY,
    Description NVARCHAR(100) NOT NULL,
    IsImmutable BIT NOT NULL DEFAULT 0
);
INSERT INTO ref.WorkflowVersionStatusCodes VALUES
    ('Draft',     'Editable by its author',                       0),
    ('Promoted',  'Live in at least one environment; read-only',  1),
    ('Archived',  'Superseded, retained for history',              1);

CREATE TABLE ref.CredentialDecisionCodes (
    DecisionCode NVARCHAR(10) PRIMARY KEY
);
INSERT INTO ref.CredentialDecisionCodes VALUES ('Allow'), ('Deny');

CREATE TABLE ref.EnvironmentCodes (
    EnvironmentCode NVARCHAR(20) PRIMARY KEY
);
INSERT INTO ref.EnvironmentCodes VALUES ('Dev'), ('Staging'), ('Prod');
-- Added by 0028_Ref_EnvironmentPromotionReview.sql: RequiresSeparateApprover BIT NOT NULL DEFAULT 1,
-- 0 for Dev. Whether a promotion there must be approved by someone other than the version's author.
GO
```

### 4.1 `tenancy`

```sql
CREATE TABLE tenancy.Tenants (
    TenantId             UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Name                 NVARCHAR(200) NOT NULL,
    DataResidencyRegion  NVARCHAR(50)  NOT NULL,
    CreatedAt            DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Tenants_Name UNIQUE (Name)
);

-- Users are global identities; membership is per-tenant (many-to-many).
CREATE TABLE tenancy.Users (
    UserId                   UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Email                    NVARCHAR(256) NOT NULL,
    IdentityProviderSubject  NVARCHAR(256) NOT NULL,
    DisplayName              NVARCHAR(200) NOT NULL,
    CreatedAt                DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Users_Email UNIQUE (Email),
    CONSTRAINT UQ_Users_IdpSubject UNIQUE (IdentityProviderSubject)
);

CREATE TABLE tenancy.TenantUsers (
    TenantId  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    UserId    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    JoinedAt  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (TenantId, UserId)
);

CREATE TABLE tenancy.Roles (
    RoleId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Name    NVARCHAR(50) NOT NULL,
    CONSTRAINT UQ_Roles_Name UNIQUE (Name)
    -- seed rows: Viewer, Author, Approver, Admin
);

-- A user's role is scoped per tenant: Admin in tenant A can be Viewer in tenant B.
CREATE TABLE tenancy.TenantUserRoles (
    TenantId  UNIQUEIDENTIFIER NOT NULL,
    UserId    UNIQUEIDENTIFIER NOT NULL,
    RoleId    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Roles(RoleId),
    PRIMARY KEY (TenantId, UserId, RoleId),
    FOREIGN KEY (TenantId, UserId) REFERENCES tenancy.TenantUsers(TenantId, UserId)
);

CREATE TABLE tenancy.TenantQuotas (
    TenantId                    UNIQUEIDENTIFIER PRIMARY KEY REFERENCES tenancy.Tenants(TenantId),
    MaxActiveRuns               INT     NOT NULL DEFAULT 50,
    MaxTokensPerDay             BIGINT  NOT NULL DEFAULT 5000000,
    MaxCredentialLeasesPerHour  INT     NOT NULL DEFAULT 500
);
```

### 4.2 `registry`

```sql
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

-- Immutable once Status leaves 'Draft' — enforced by trigger, see §6.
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

-- Current promoted pointer per (workflow, environment) — one row, overwritten on promote/rollback.
CREATE TABLE registry.WorkflowPromotions (
    WorkflowId         UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowDefinitions(WorkflowId),
    Environment        NVARCHAR(20) NOT NULL REFERENCES ref.EnvironmentCodes(EnvironmentCode),
    PromotedVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowVersions(WorkflowVersionId),
    PromotedAt         DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (WorkflowId, Environment)
);

-- Append-only audit trail — never updated, only inserted. Current state lives in WorkflowPromotions.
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

-- What credential scopes a given version is authorized to request — read by the Credential Broker's policy check.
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

-- Added by build-workflow-registry (Tier 2): component-technical-specification.md §4's
-- IPromotionService requires maker-checker separation "configurable per tenant policy," but no
-- per-tenant policy table existed anywhere in this schema as originally specified. One row per
-- tenant; a missing row means "use the secure default" (require maker-checker), evaluated in
-- application code rather than a DB default this table doesn't need.
CREATE TABLE registry.TenantPromotionPolicy (
    TenantId             UNIQUEIDENTIFIER PRIMARY KEY REFERENCES tenancy.Tenants(TenantId),
    RequireMakerChecker  BIT NOT NULL DEFAULT 1,
    UpdatedAt            DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

-- Added by build-workflow-registry (Tier 2): the durable idempotency ledger behind "trigger
-- evaluation is idempotent - a scheduler restart re-firing a cron trigger must not double-start a
-- run." An in-memory guard cannot survive the exact restart this requirement is about; the
-- primary key itself is the concurrency guard (an insert violating it means this occurrence
-- already fired), applying the "conditional update, never read-then-write" discipline to inserts.
CREATE TABLE registry.TriggerFireLog (
    TriggerId  UNIQUEIDENTIFIER NOT NULL REFERENCES registry.Triggers(TriggerId),
    FireKey    NVARCHAR(100) NOT NULL,
    FiredAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (TriggerId, FireKey)
);
```

### 4.3 `execution`

```sql
-- Thin pointer row. Full replay-safe history is owned by Durable Task Framework's
-- own instance-store tables (DurableTask.SqlServer) — this row correlates the two.
CREATE TABLE execution.RunHistory (
    RunId              UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId           UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    WorkflowVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowVersions(WorkflowVersionId),
    TriggerId          UNIQUEIDENTIFIER NULL REFERENCES registry.Triggers(TriggerId),
    Status             NVARCHAR(20) NOT NULL REFERENCES ref.RunStatusCodes(StatusCode),
    DtfInstanceId      NVARCHAR(100) NOT NULL,
    StartedAt          DATETIME2 NULL,
    CompletedAt        DATETIME2 NULL,
    RerunOfRunId       UNIQUEIDENTIFIER NULL REFERENCES execution.RunHistory(RunId), -- added by build-run-operations (0030): the run this one repeats
    CONSTRAINT UQ_RunHistory_DtfInstance UNIQUE (DtfInstanceId),
    INDEX IX_RunHistory_Tenant_Status (TenantId, Status),
    INDEX IX_RunHistory_WorkflowVersion (WorkflowVersionId),
    INDEX IX_RunHistory_RerunOfRunId (RerunOfRunId)
);

-- Split from RunHistory: input payloads can be large and are written once,
-- read rarely — keeping them off the frequently-scanned status row is a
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

-- Added by build-run-operations (migration 0030, component spec section 22). One row per run whose
-- cancellation was requested: the durable "cancellation requested" fact the Console shows on a Running or
-- Paused run (there is deliberately no ninth run status). The PRIMARY KEY on RunId is what makes a repeat
-- request a no-op; a pending dispatch reads it to decide not to start a run that was cancelled first.
CREATE TABLE execution.RunCancellationRequests (
    RunId        UNIQUEIDENTIFIER NOT NULL PRIMARY KEY REFERENCES execution.RunHistory(RunId),
    RequestedBy  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    RequestedAt  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Reason       NVARCHAR(500) NULL
);

-- Added by build-web-api-gateway (Tier 2): component-technical-specification.md §3 requires
-- "every write endpoint accepts an Idempotency-Key header and de-duplicates on it," but no such
-- table existed here as originally written. Scoped entirely within execution.* (this component's
-- own schema per this table's "Owned by" note above) — mirrors the same additive-table precedent
-- registry.TenantPromotionPolicy/TriggerFireLog already set for build-workflow-registry. Keyed by
-- (TenantId, Endpoint, IdempotencyKey), not the caller-supplied key alone, since a bare key string
-- is only meaningful scoped to one tenant calling one endpoint; the composite PRIMARY KEY is the
-- concurrency guard itself (insert-first-then-act), and the stored response lets a genuine retry
-- receive the exact same response the original request produced.
CREATE TABLE execution.IdempotencyKeys (
    TenantId            UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    Endpoint            NVARCHAR(200)    NOT NULL,
    IdempotencyKey      NVARCHAR(200)    NOT NULL,
    RequestBodyHash     BINARY(32)       NOT NULL,
    ResponseStatusCode  INT              NOT NULL,
    ResponseBodyJson    NVARCHAR(MAX)    NULL,
    CreatedAt           DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_IdempotencyKeys PRIMARY KEY (TenantId, Endpoint, IdempotencyKey)
);

-- DENORMALIZED READ PROJECTION — see §5.1. Rebuilt from DTF's own history;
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
```

### 4.4 `hitl`

```sql
CREATE TABLE hitl.ApprovalTasks (
    ApprovalTaskId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId           UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    NodeId          NVARCHAR(100) NOT NULL,
    Status          NVARCHAR(20) NOT NULL REFERENCES ref.ApprovalStatusCodes(StatusCode),
    AssigneeRule    NVARCHAR(200) NOT NULL,
    SlaDeadline     DATETIME2 NOT NULL,
    ResolvedBy      UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    Decision        NVARCHAR(20) NULL CHECK (Decision IN ('Approved', 'Rejected')),
    Comment         NVARCHAR(1000) NULL,
    ResolvedAt      DATETIME2 NULL,
    CreatedAt       DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_ApprovalTasks_Run (RunId),
    INDEX IX_ApprovalTasks_Pending (Status, SlaDeadline) WHERE Status = 'Pending'
);

-- 1:many off ApprovalTasks — a task can be notified, re-notified, and escalated.
CREATE TABLE hitl.NotificationLog (
    NotificationId   UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    ApprovalTaskId   UNIQUEIDENTIFIER NOT NULL REFERENCES hitl.ApprovalTasks(ApprovalTaskId),
    Channel          NVARCHAR(30) NOT NULL, -- 'Email' | 'Teams' | 'Slack'
    SentTo           NVARCHAR(256) NOT NULL,
    SentAt           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    DeliveryStatus   NVARCHAR(20) NOT NULL,
    INDEX IX_NotificationLog_Task (ApprovalTaskId)
);

CREATE TABLE hitl.SlaEscalations (
    EscalationId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    ApprovalTaskId  UNIQUEIDENTIFIER NOT NULL REFERENCES hitl.ApprovalTasks(ApprovalTaskId),
    EscalatedTo     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    EscalatedAt     DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Reason          NVARCHAR(200) NOT NULL
);
```

### 4.5 `security`

```sql
-- Insert-only. No application role holds UPDATE/DELETE grants on this table (see §6).
CREATE TABLE security.CredentialAuditLog (
    AuditId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId        UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    TargetType   NVARCHAR(50) NOT NULL,
    ScopeName    NVARCHAR(100) NOT NULL,
    Decision     NVARCHAR(10) NOT NULL REFERENCES ref.CredentialDecisionCodes(DecisionCode),
    Reason       NVARCHAR(200) NULL,
    IssuedAt     DATETIME2 NULL,
    ExpiresAt    DATETIME2 NULL,
    RevokedAt    DATETIME2 NULL,
    INDEX IX_CredentialAuditLog_Run (RunId)
);

-- Pointer only — the recording bytes live in the Object Store.
CREATE TABLE security.SessionRecordingIndex (
    SessionRecordingId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId               UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    NodeId              NVARCHAR(100) NOT NULL,
    TargetType          NVARCHAR(50) NOT NULL,
    StoragePath         NVARCHAR(500) NOT NULL,
    StartedAt           DATETIME2 NOT NULL,
    EndedAt             DATETIME2 NULL,
    INDEX IX_SessionRecordingIndex_Run (RunId)
);
```

### 4.6 `knowledge`

```sql
-- TenantId NULL = a shared/global bundle available to every tenant.
CREATE TABLE knowledge.KnowledgeBundles (
    BundleId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId      UNIQUEIDENTIFIER NULL REFERENCES tenancy.Tenants(TenantId),
    Name          NVARCHAR(200) NOT NULL,
    SourceUri     NVARCHAR(500) NOT NULL,
    Format        NVARCHAR(20) NOT NULL CHECK (Format IN ('OKF', 'VectorIndex')),
    Version       NVARCHAR(50) NOT NULL,
    RegisteredAt  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

-- Pointer only — the artifact bytes live in the Object Store.
CREATE TABLE knowledge.RunArtifacts (
    ArtifactId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId         UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    NodeId        NVARCHAR(100) NOT NULL,
    ArtifactType  NVARCHAR(30) NOT NULL CHECK (ArtifactType IN ('Screenshot', 'File', 'Transcript')),
    StoragePath   NVARCHAR(500) NOT NULL,
    CreatedAt     DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_RunArtifacts_Run (RunId)
);
```

### 4.7 `connectors`

```sql
CREATE TABLE connectors.ConnectorRegistry (
    ConnectorId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    ConnectorType  NVARCHAR(100) NOT NULL,
    DisplayName    NVARCHAR(200) NOT NULL,
    Version        NVARCHAR(50) NOT NULL,
    CONSTRAINT UQ_ConnectorRegistry_Type UNIQUE (ConnectorType)
);

-- Normalized rather than a JSON/CSV column — makes "find every connector
-- supporting screenshot capture" a plain join instead of a string search.
CREATE TABLE connectors.ConnectorCapabilities (
    ConnectorId  UNIQUEIDENTIFIER NOT NULL REFERENCES connectors.ConnectorRegistry(ConnectorId),
    Capability   NVARCHAR(50) NOT NULL, -- 'Screenshot' | 'ScreenRecording' | 'FileUpload' | ...
    PRIMARY KEY (ConnectorId, Capability)
);
```

### 4.8 `observability`

```sql
-- DENORMALIZED AGGREGATE — see §5.2. Rolled up from spans recorded in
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
```

---

## 4.1 Added 2026-10-02 — Projects, Work Queues, Assets, and RBAC extension

New scope backing `component-technical-specification.md` §§15–19 (the orchestrator-console
expansion). These are **new, additive DbUp scripts** layered onto the already-`Approved`
`build-data-model-migrations` chunk — no existing script, table, or trigger from §4 above is
modified. `registry.WorkflowDefinitions` — an existing table — gains a nullable `ProjectId` via
`ALTER TABLE ... ADD`, never a recreated table. `queues.WorkQueues` and `assets.Assets` are
brand-new tables created fresh by their own chunks, with `ProjectId` inline from the start — no
`ALTER` involved for either.

```sql
-- Owned by: Projects Service
CREATE TABLE projects.Projects (
    ProjectId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    Name         NVARCHAR(200) NOT NULL,
    Description  NVARCHAR(1000) NULL,
    StatusId     TINYINT NOT NULL REFERENCES ref.ProjectStatusCodes(StatusId),
    CreatedBy    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Projects_Tenant_Name UNIQUE (TenantId, Name),
    INDEX IX_Projects_Tenant (TenantId)
);

-- Owned by: Projects Service. Persona (RoleId) is the assignment's grant, per §18 — not a
-- project-local role of its own.
--
-- Corrected 2026-10-02 (build-projects-service post-completion, Architect Luke Cage + security
-- reviewer Blade, escalation E2): the original draft FK'd UserId straight to the global
-- tenancy.Users, so a caller with projects.manage in tenant A could grant project membership to
-- a user who only exists in tenant B — harmless today, a live privilege-escalation path the
-- moment build-platform-dashboard/build-console-orchestrator-modules read ProjectMembers as an
-- authorization source. Fixed by adding TenantId and FK'ing (TenantId, UserId) to the composite
-- tenancy.TenantUsers(TenantId, UserId) instead — a user must actually belong to the tenant to be
-- added. This closes "is this user in this tenant at all" at the database level; "does this
-- project also belong to that tenant" is the application-layer check EfProjectMemberStore's own
-- tenant-scoped MERGE already has to make (the same fix as revision item R5).
CREATE TABLE projects.ProjectMembers (
    ProjectId  UNIQUEIDENTIFIER NOT NULL REFERENCES projects.Projects(ProjectId),
    TenantId   UNIQUEIDENTIFIER NOT NULL,
    UserId     UNIQUEIDENTIFIER NOT NULL,
    RoleId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Roles(RoleId),
    AddedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (ProjectId, UserId),
    CONSTRAINT FK_ProjectMembers_TenantUser FOREIGN KEY (TenantId, UserId) REFERENCES tenancy.TenantUsers(TenantId, UserId)
);

-- Additive: existing table, new nullable column. Workflows with ProjectId = NULL remain valid
-- and visible under "all projects" — this is not a breaking change to any Tier 1/2 chunk.
ALTER TABLE registry.WorkflowDefinitions ADD ProjectId UNIQUEIDENTIFIER NULL
    CONSTRAINT FK_WorkflowDefinitions_Project REFERENCES projects.Projects(ProjectId);

-- DOCUMENTED ADDITION (build-projects-service, not in this section's original DDL draft): an
-- index on the new FK column, added alongside it in the same migration script
-- (0014_Projects_SchemaAndTables.sql). An unindexed foreign key on a frequently-joined column is a
-- deadlock/scan amplifier under load, not just a performance nit, and the entire point of this
-- additive column is to let a later reader (build-console-orchestrator-modules' workflow list,
-- scoped by ProjectId) filter on it directly — an anticipated query pattern from a later chunk,
-- not one build-projects-service itself issues, flagged here per this section's own
-- data-dictionary discipline rather than added silently.
CREATE INDEX IX_WorkflowDefinitions_Project ON registry.WorkflowDefinitions(ProjectId);

-- Owned by: Work Queues Service
CREATE TABLE queues.WorkQueues (
    QueueId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    Name         NVARCHAR(200) NOT NULL,
    MaxRetries   INT NOT NULL DEFAULT 3,
    CreatedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_WorkQueues_Tenant_Name UNIQUE (TenantId, Name),
    INDEX IX_WorkQueues_Tenant (TenantId)
);

-- Owned by: Work Queues Service. ClaimNextAsync (component spec §16) issues one conditional
-- UPDATE against this table keyed on (QueueId, StatusId) — the IX_QueueItems_Claimable index
-- below is exactly that query's access path, not a speculative index.
CREATE TABLE queues.QueueItems (
    ItemId                  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    QueueId                 UNIQUEIDENTIFIER NOT NULL REFERENCES queues.WorkQueues(QueueId),
    StatusId                TINYINT NOT NULL REFERENCES ref.QueueItemStatusCodes(StatusId),
    Priority                INT NOT NULL DEFAULT 0,
    SpecificContent         NVARCHAR(MAX) NOT NULL, -- validated JSON
    Reference               NVARCHAR(400) NULL,     -- idempotent-add key; see §16 IQueueWriter
    RetryCount              INT NOT NULL DEFAULT 0,
    ProcessedByConsumerId   UNIQUEIDENTIFIER NULL,
    CreatedAt               DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    StartedAt               DATETIME2 NULL,
    EndedAt                 DATETIME2 NULL,
    DueDate                 DATETIME2 NULL,
    OutputData              NVARCHAR(MAX) NULL,
    ExceptionMessage        NVARCHAR(MAX) NULL,
    INDEX IX_QueueItems_Claimable (QueueId, StatusId, Priority, CreatedAt)
);

-- Corrected 2026-10-02 (build-queues-service pre-start, Architect Nightcrawler, verified
-- empirically against the real .\SRI instance): SQL Server treats multiple NULLs as duplicates
-- in a table-level UNIQUE constraint, so `UNIQUE (QueueId, Reference)` as a constraint would
-- permit at most one reference-less item per queue ever — while AddItemAsync's Reference is
-- optional and a null Reference is the ordinary, unlimited case. A filtered unique index (same
-- idiom this file already uses at §4.4's `IX_ApprovalTasks_Pending`) is the fix: it only applies
-- the constraint to rows where Reference is actually provided.
CREATE UNIQUE INDEX UQ_QueueItems_Queue_Reference ON queues.QueueItems(QueueId, Reference) WHERE Reference IS NOT NULL;

-- Owned by: Assets Service. Exactly one of TextValue/IntegerValue/BoolValue/JsonValue is non-null
-- per AssetTypeId; CredentialTargetType/CredentialScopeName are both non-null, together, only
-- when AssetTypeId = Credential. This table never gains a column capable of holding a raw secret
-- — see component spec §17's checklist.
--
-- Corrected 2026-10-02 (build-assets-service pre-start, Architect Moon Knight): the Credential
-- Broker's real CredentialScope value object is a required (TargetType, ScopeName) pair, not a
-- single name (AgentPlatform.CredentialBroker.Domain.ValueObjects.CredentialScope.cs) — a single
-- NVARCHAR column could not construct one. Two columns, not an encoded single string, so no
-- parsing convention needs inventing at this high-blast-radius seam.
CREATE TABLE assets.Assets (
    AssetId                UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId               UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId              UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    Name                   NVARCHAR(200) NOT NULL,
    AssetTypeId            TINYINT NOT NULL REFERENCES ref.AssetTypeCodes(AssetTypeId),
    TextValue              NVARCHAR(MAX) NULL,
    IntegerValue           BIGINT NULL,
    BoolValue              BIT NULL,
    JsonValue              NVARCHAR(MAX) NULL,
    CredentialTargetType   NVARCHAR(100) NULL, -- CredentialScope.TargetType; set together with ScopeName or not at all
    CredentialScopeName    NVARCHAR(200) NULL, -- CredentialScope.ScopeName
    CreatedAt              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Assets_Tenant_Project_Name UNIQUE (TenantId, ProjectId, Name)
);

-- Owned by: Identity & Access Service (lives in the pre-existing tenancy schema alongside
-- tenancy.Roles, which Multi-Tenancy still owns — this table's owning *service* is the newer
-- chunk layered on top, per component spec §18). A Permission is a fine-grained code; a persona
-- (tenancy.Roles row) is a named bundle of them via RolePermissions.
CREATE TABLE tenancy.Permissions (
    PermissionId UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Code         NVARCHAR(100) NOT NULL,
    CONSTRAINT UQ_Permissions_Code UNIQUE (Code)
);

CREATE TABLE tenancy.RolePermissions (
    RoleId       UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Roles(RoleId),
    PermissionId UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Permissions(PermissionId),
    PRIMARY KEY (RoleId, PermissionId)
);
```

**New `ref.*` seed tables** (same pattern as every other categorical column in §4): `ref.ProjectStatusCodes`
(`Active`, `Archived`), `ref.QueueItemStatusCodes` (`New`, `InProgress`, `Successful`, `Failed`,
`Abandoned`), `ref.AssetTypeCodes` (`Text`, `Integer`, `Bool`, `Json`, `Credential`).

**Persona seed data — corrected 2026-10-02** (found live against `.\SRI`/`AgentPlatformDev` during
`build-identity-access-service` pre-start, Architect Cyclops): `tenancy.Roles` already carries four
seeded rows from Tier 1's `0002_Tenancy.sql` under a live `UQ_Roles_Name` constraint — `Viewer`,
`Author`, `Approver`, `Admin` — with 45 real `Admin` and 13 real `Approver` assignments already in
place. The seed pass for `tenancy.Permissions`/`tenancy.RolePermissions` must **not** insert a
competing five-name set (the original draft's `Administrator`/`Project Owner`/`Developer` would
both collide with the unique constraint and orphan `build-approvals-hitl`'s `OverrideRoleName`/
`EscalationRoleName`, which default to the literal string `"Admin"`). Instead: `RolePermissions`
rows attach to the **existing** `Admin`/`Author`/`Approver`/`Viewer` `RoleId`s (looked up by
`Name`, never re-inserted or renamed), and exactly **one** new role is `INSERT`ed —
`Project Owner` — since project-scoped management has no pre-existing row to reuse. Permission
codes: `runs.view`, `runs.start`, `runs.cancel` (added by migration 0030 for Admin, Project Owner and Author), `approvals.resolve`, `projects.manage`, `queues.manage`,
`assets.manage`, `personas.manage`, granted per role per the exact matrix in
`build-identity-access-service/SKILL.md`'s Deliverables (the authoritative grant table — §18
itself names the mechanism, not the per-role grants).
Ships in the same migration pass, per §18's checklist.

---

## 4.2 Added 2026-11-08 — Agent catalog (`agents` schema)

Added by `build-agent-catalog` (Tier 10, migration `0033`), component-technical-specification.md §21.
Owning service: the Agent Catalog (`AgentPlatform.AgentCatalog.*`), hosted through the Web API Gateway.
Reusable, versioned Agent and Tool definitions. A workflow pins one exact `AgentVersionId`; a
`Published` version never changes.

Differences from the §21 sketch (all additive; the migration is authoritative):

- `agents.ToolVersions` gains `PublishedBy` (the §21 DDL has it only on `AgentVersions`), so a tool's
  publisher is recorded like an agent's.
- A `Draft` row has no `PublishedAt`/`PublishedBy` and a `Published` row has both (`CHECK`).
- At most one `Draft` per agent and per tool (filtered unique index `UX_*_OneDraft`), so concurrent
  saves converge on one draft.
- `CredentialTargetType` and `CredentialScopeName` are both set or both `NULL` (`CHECK`). They are
  pointers only: no column in the schema can hold a secret.
- `ToolVersions.ConnectorType` is a `FOREIGN KEY` to `connectors.ConnectorRegistry(ConnectorType)`
  (that column is already `UNIQUE`), `OperationConfigJson`/`InputSchemaJson` are `ISJSON` checked, and
  the limits are positive (`CHECK`).
- `AgentVersions.AuthoredBy` means the **last user to save the draft's content** (maker-checker).
- Migration `0038` (`build-agent-tool-calling`, 2026-11-12) adds `MaxToolCallsPerResponse` (default 8, 1 to 64)
  and `MaxToolCallsPerNode` (default 32, 1 to 1000) to `AgentVersions`, with per response not above per node.
  Existing Draft and Published rows take the defaults through the column default (DDL, so no trigger fires);
  the Published-immutable trigger now also compares both caps on publish, so a published version's caps are the
  publish-time snapshot. New table `agents.TenantAgentSettings` (one optional row per tenant: the tenant
  maximums, `UpdatedAt`, `UpdatedByUserId`); no row means the platform defaults, applied in code. The executor
  enforces min(version cap, current tenant maximum); lowering a maximum never edits a version. Grants: the
  schema-wide `app_role` grant of `0033` covers the new table.
- Migration `0034` (`build-agent-catalog-hardening`, 2026-11-08) adds `[RowVersion] ROWVERSION NOT NULL` to
  `AgentVersions` and `ToolVersions` (the publish `If-Match` token), and `CapturedToolName` and
  `CapturedToolDescription` to `ToolVersions` (the identity the model sees, copied from `agents.Tools` at
  publish; existing Published rows are backfilled; `CK_ToolVersions_CapturedIdentity` requires both on a
  `Published` row and NULL on a `Draft`).

```sql
CREATE TABLE agents.Agents (
    AgentId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Agents PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId), -- NULL = tenant-wide
    Name         NVARCHAR(200)    NOT NULL,
    Description  NVARCHAR(1000)   NULL,
    OwnerUserId  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt    DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ArchivedAt   DATETIME2        NULL,
    INDEX IX_Agents_Tenant_Project (TenantId, ProjectId)
);

CREATE TABLE agents.AgentVersions (
    AgentVersionId      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_AgentVersions PRIMARY KEY DEFAULT NEWID(),
    AgentId             UNIQUEIDENTIFIER NOT NULL REFERENCES agents.Agents(AgentId),
    VersionNumber       INT              NOT NULL,
    Status              NVARCHAR(20)     NOT NULL CHECK (Status IN ('Draft', 'Published')),
    SystemInstructions  NVARCHAR(MAX)    NOT NULL,
    ModelAlias          NVARCHAR(100)    NULL, -- NULL = the tenant's default route
    MaxIterations       INT              NOT NULL CHECK (MaxIterations > 0),
    MaxContextTokens    INT              NOT NULL CHECK (MaxContextTokens > 0),
    MaxToolCallsPerResponse INT          NOT NULL CONSTRAINT DF_AgentVersions_MaxToolCallsPerResponse DEFAULT 8  CONSTRAINT CK_AgentVersions_MaxToolCallsPerResponse CHECK (MaxToolCallsPerResponse BETWEEN 1 AND 64), -- 0038
    MaxToolCallsPerNode     INT          NOT NULL CONSTRAINT DF_AgentVersions_MaxToolCallsPerNode     DEFAULT 32 CONSTRAINT CK_AgentVersions_MaxToolCallsPerNode     CHECK (MaxToolCallsPerNode BETWEEN 1 AND 1000), -- 0038
    AuthoredBy          UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId), -- the LAST user to save the content
    PublishedBy         UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    [RowVersion]        ROWVERSION       NOT NULL, -- 0034: publish concurrency token
    CreatedAt           DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PublishedAt         DATETIME2        NULL,
    CONSTRAINT UQ_AgentVersions_Number UNIQUE (AgentId, VersionNumber),
    CONSTRAINT CK_AgentVersions_PublishFields CHECK (
        (Status = 'Draft'     AND PublishedAt IS NULL     AND PublishedBy IS NULL)
     OR (Status = 'Published' AND PublishedAt IS NOT NULL AND PublishedBy IS NOT NULL)),
    CONSTRAINT CK_AgentVersions_ToolCallCapsOrder CHECK (MaxToolCallsPerResponse <= MaxToolCallsPerNode) -- 0038
);

-- One draft per agent: concurrent saves cannot fork the draft.
CREATE UNIQUE INDEX UX_AgentVersions_OneDraft ON agents.AgentVersions (AgentId) WHERE Status = 'Draft';

CREATE TABLE agents.Tools (
    ToolId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Tools PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId    UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    Name         NVARCHAR(100)    NOT NULL, -- the name the model sees
    Description  NVARCHAR(1000)   NOT NULL,
    CreatedAt    DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    ArchivedAt   DATETIME2        NULL,
    CONSTRAINT UQ_Tools_Tenant_Name UNIQUE (TenantId, Name)
);

CREATE TABLE agents.ToolVersions (
    ToolVersionId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ToolVersions PRIMARY KEY DEFAULT NEWID(),
    ToolId                UNIQUEIDENTIFIER NOT NULL REFERENCES agents.Tools(ToolId),
    VersionNumber         INT              NOT NULL,
    Status                NVARCHAR(20)     NOT NULL CHECK (Status IN ('Draft', 'Published')),
    ConnectorType         NVARCHAR(100)    NOT NULL REFERENCES connectors.ConnectorRegistry(ConnectorType),
    OperationConfigJson   NVARCHAR(MAX)    NOT NULL CHECK (ISJSON(OperationConfigJson) = 1),
    InputSchemaJson       NVARCHAR(MAX)    NOT NULL CHECK (ISJSON(InputSchemaJson) = 1),
    SideEffect            NVARCHAR(20)     NOT NULL CHECK (SideEffect IN ('ReadOnly', 'Write')),
    CredentialTargetType  NVARCHAR(50)     NULL, -- a pointer only, never a secret
    CredentialScopeName   NVARCHAR(100)    NULL,
    AuthoredBy            UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    PublishedBy           UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId), -- added beyond section 21
    [RowVersion]               ROWVERSION     NOT NULL,  -- 0034: publish concurrency token
    CapturedToolName           NVARCHAR(100)  NULL,      -- 0034: set at publish
    CapturedToolDescription    NVARCHAR(1000) NULL,      -- 0034: set at publish
    CreatedAt             DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    PublishedAt           DATETIME2        NULL,
    CONSTRAINT UQ_ToolVersions_Number UNIQUE (ToolId, VersionNumber),
    CONSTRAINT CK_ToolVersions_CredentialPair CHECK (
        (CredentialTargetType IS NULL AND CredentialScopeName IS NULL)
     OR (CredentialTargetType IS NOT NULL AND CredentialScopeName IS NOT NULL)),
    CONSTRAINT CK_ToolVersions_PublishFields CHECK (
        (Status = 'Draft'     AND PublishedAt IS NULL     AND PublishedBy IS NULL)
     OR (Status = 'Published' AND PublishedAt IS NOT NULL AND PublishedBy IS NOT NULL))
);

CREATE UNIQUE INDEX UX_ToolVersions_OneDraft ON agents.ToolVersions (ToolId) WHERE Status = 'Draft';

CREATE TABLE agents.AgentVersionTools (
    AgentVersionId  UNIQUEIDENTIFIER NOT NULL REFERENCES agents.AgentVersions(AgentVersionId),
    ToolVersionId   UNIQUEIDENTIFIER NOT NULL REFERENCES agents.ToolVersions(ToolVersionId),
    CONSTRAINT PK_AgentVersionTools PRIMARY KEY (AgentVersionId, ToolVersionId)
);

-- 0038: one optional row per tenant; NO ROW means the platform defaults (8 and 32), applied in code.
CREATE TABLE agents.TenantAgentSettings (
    TenantId                UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_TenantAgentSettings PRIMARY KEY REFERENCES tenancy.Tenants(TenantId),
    MaxToolCallsPerResponse INT              NOT NULL CHECK (MaxToolCallsPerResponse BETWEEN 1 AND 64),
    MaxToolCallsPerNode     INT              NOT NULL CHECK (MaxToolCallsPerNode BETWEEN 1 AND 1000),
    UpdatedAt               DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedByUserId         UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    CONSTRAINT CK_TenantAgentSettings_Order CHECK (MaxToolCallsPerResponse <= MaxToolCallsPerNode)
);
```

**Integrity triggers** (the database-level backstop for the service rules; one `app_role` cannot be
granted `UPDATE` per row, so immutability is a trigger, not a grant):

| Trigger | Rule (error number) |
|---|---|
| `agents.TR_AgentVersions_PublishedImmutable` (`AFTER UPDATE`) | A `Published` row is never updated (50321), so its tool-call caps are frozen too. A `Draft` becomes `Published` only with its content, caps included, unchanged (50322), every linked tool version `Published` (50323), and not by its author when any linked tool is `Write` or has a credential scope (50324). |
| `agents.TR_AgentVersions_PublishedNotDeletable` | A `Published` agent version cannot be deleted (50325). |
| `agents.TR_ToolVersions_PublishedImmutable` | A `Published` tool version is never updated (50331); publishing leaves content unchanged (50332). |
| `agents.TR_ToolVersions_PublishedNotDeletable` | A `Published` tool version cannot be deleted (50333). |
| `agents.TR_ToolVersions_PublishGuard` (0034, `AFTER UPDATE`) | On Draft to Published, the captured name and description must equal the tool's current ones (50335), and the author cannot publish a version that is `Write` or has a credential scope (50336). |
| `agents.TR_AgentVersions_PublisherAuthoredTool` (0034, `AFTER UPDATE`) | An agent version cannot be published by the author of a pinned tool version that is `Write` or has a credential scope (50327). The original author rule (50324) is ordered first. |
| `agents.TR_AgentVersionTools_Guard` | The links of a `Published` agent version cannot be added or removed (50341, 50342), and a link cannot join an agent and a tool of different tenants (50343). |

Grants: `0033_Agents_SecurityGrants.sql` gives `app_role` CRUD on the schema. Permissions
`agents.view`, `agents.manage`, `agents.publish` and `tools.manage` are seeded by
`0033_Agents_SeedPermissions.sql`, and `tools.publish` by `0034_Agents_SeedToolsPublish.sql`, attached to
the existing personas by role name:

| Code | Admin | Project Owner | Author | Approver | Viewer |
|---|---|---|---|---|---|
| `agents.view` | yes | yes | yes | yes | yes |
| `agents.manage` | yes | yes | yes | no | no |
| `agents.publish` | yes | yes | no | yes | no |
| `tools.manage` | yes | yes | yes | no | no |
| `tools.publish` | yes | yes | no | yes | no |

---

## 5. Normalization notes

### 5.1 What's in 3NF, and why

- **1NF** — every column holds a single atomic value. The one place a list naturally wants to appear — a connector's capabilities — is pulled into its own `connectors.ConnectorCapabilities` table instead of a comma-separated column, precisely so it stays queryable and atomic.
- **2NF** — every non-key attribute depends on the *whole* primary key. This matters most for composite-key tables: `tenancy.TenantUserRoles (TenantId, UserId, RoleId)` carries no attribute besides the key itself, so 2NF is trivially satisfied. Every other table uses a single-column surrogate key, which removes partial-dependency risk by construction.
- **3NF** — no non-key attribute depends on another non-key attribute. This is why `execution.RunHistory` stores `TenantId` and `WorkflowVersionId` as foreign keys rather than also caching `TenantName` or `WorkflowName` on the row — those names are transitively reachable through a join, and duplicating them would mean an update anomaly the moment a workflow is renamed.

### 5.2 The two deliberate exceptions

- **`execution.NodeExecutionLog`** is a denormalized projection of Durable Task Framework's own event-sourced orchestration history. DTF's history format is optimized for replay, not for `WHERE NodeType = 'X' AND Status = 'Failed'`-style reporting queries. This table exists solely to make the console's search and analytics views fast; if it and DTF's history ever disagree, DTF's history is correct and this table is rebuilt from it.
- **`observability.CostLedger`** is a rolled-up aggregate of spans that live in Arize/OTel, not in SQL Server. It exists to make per-tenant budget enforcement and billing queries a simple SQL aggregate instead of a call out to the telemetry backend on every check. The full per-call trace, with prompt/response content, is never duplicated here — only the numbers needed for cost accounting.

Both are documented in their `CREATE TABLE` comment so a future migration never "fixes" them into a foreign-keyed relationship that would defeat their purpose.

---

## 6. Cross-cutting integrity rules

- **Tenant scoping.** Every table that isn't a `ref.*` lookup or the global `tenancy.Users` carries a `TenantId` — directly, or transitively through `RunId`/`WorkflowId`/`WorkflowVersionId`. This is what the Multi-Tenancy library's EF Core global query filters key off; a table missing this chain is a bug, not a design choice, and should fail a startup-time schema check.
- **Immutability of promoted versions.** `registry.WorkflowVersions.GraphDocument` must not change once `Status` leaves `Draft`. Enforce this with an `INSTEAD OF UPDATE` trigger that rejects any update touching `GraphDocument` where the row's current `Status <> 'Draft'`, as a database-level backstop to the application-layer guard already described in the component spec.
- **Immutability of published agent and tool versions.** `agents.AgentVersions` and `agents.ToolVersions` rows are frozen once `Status = 'Published'`, and a published agent version's tool links are frozen with them. Enforced with `AFTER` triggers that `THROW` (§4.2 above), because a single `app_role` cannot be granted `UPDATE` per row.
- **Insert-only audit tables.** `security.CredentialAuditLog` and `registry.PromotionHistory` should have `UPDATE` and `DELETE` revoked from every application database role except a break-glass admin role — enforced with `DENY UPDATE, DELETE ON security.CredentialAuditLog TO [app_role]`, not left to convention.
- **Cross-database caveat.** If the Credential Broker is deployed as a genuinely separate database for network isolation (see the blueprint's placement decision), `security.CredentialAuditLog.RunId` becomes a *logical* reference rather than an enforced `FOREIGN KEY` — reconciliation between the two databases then needs a periodic consistency check rather than relying on the constraint.

---

## 7. Checklist

**Design & build**
- [ ] Every table's owning service matches the schema map in §2 — no service is granted write access outside its own schema
- [ ] Every categorical/status column is an FK into a `ref.*` table, not a `CHECK`-constrained string
- [ ] Every tenant-scoped table participates in the `TenantId` chain the Multi-Tenancy library's query filters depend on
- [ ] `NodeExecutionLog` and `CostLedger` are documented as rebuildable projections in code, not just in this file

**Integrity & security**
- [ ] `WorkflowVersions` immutability trigger in place and tested
- [ ] (Added 2026-11-08) `agents.AgentVersions`/`ToolVersions`/`AgentVersionTools` immutability triggers in place and tested with raw SQL that bypasses the services; no `agents.*` column can hold a secret (verified by schema inspection)
- [ ] `UPDATE`/`DELETE` explicitly denied on `CredentialAuditLog` and `PromotionHistory` at the database-role level
- [ ] Sensitive columns (none currently store secrets directly, but `RunInputs`/`RunOutputs` may carry data pulled from a mainframe) evaluated for column-level encryption per tenant data-classification policy

**Performance & ops**
- [ ] Every index in §4 validated against real query plans from `IWorkflowRunReader`/`IApprovalTaskQuery` before going live — an unused index is pure write-cost
- [ ] Retention/archiving job defined for `execution.RunHistory`, `NodeExecutionLog`, and `observability.CostLedger` per tenant-configured retention window
- [ ] Migration test suite runs schema changes against a populated (not empty) database before every release
- [ ] (Added 2026-10-02) `projects`/`queues`/`assets` schemas and the `ProjectId` additive columns applied via new DbUp scripts only — re-running the full script set against a database already at the Tier 3 baseline is idempotent and leaves every pre-existing row untouched
- [ ] (Added 2026-10-02) `assets.Assets` has no column capable of holding a raw secret value — verified by schema inspection, not application-code discipline alone
- [ ] (Added 2026-10-02) `queues.QueueItems`'s `IX_QueueItems_Claimable` index is validated against `IQueueConsumer.ClaimNextAsync`'s real query plan before going live, per the same rule already applied to every other index in this file
