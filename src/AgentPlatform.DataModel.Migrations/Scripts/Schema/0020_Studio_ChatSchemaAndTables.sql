-- File: 0020_Studio_ChatSchemaAndTables.sql
-- New scope backing the user's own explicit request (relayed to build-web-api-gateway as a
-- bounded, already-Approved feature addition on top of the already-shipped Workflow Studio AI
-- chat - WorkflowStudioChatController.cs, committed in 571b472/cae04b3/28d5c45/30da9f3): "store all
-- conversations/sessions, per user, per project, to resume and make edits later, can be shared to
-- different team members." Additive only: no existing script, table, or trigger from any earlier
-- Schema/ script is modified. WorkflowStudioChatController's own LLM-calling logic is untouched -
-- this script only adds the persistence this chunk hangs off of it.
--
-- NUMBERING COORDINATION (re-verified fresh by listing this folder immediately before this file
-- was written): the folder ended at 0019_Observability_CostLedgerRunIdNullable.sql at the time
-- this script was written. This script takes the next free number, 0020. A second script,
-- 0020_Studio_ChatSecurityGrants.sql, follows this one alphabetically ("ChatSchemaAndTables" <
-- "ChatSecurityGrants") and grants app_role access to the new schema this script creates - see
-- that file's own header for why it is a separate script rather than an edit of
-- 0011_SecurityGrants_AppRole.sql.
--
-- Normalization: a chat session's messages are a genuine 1:N child collection (ChatMessages),
-- never flattened into a delimited string or JSON blob on ChatSessions itself - the same "one row
-- per fact" 1NF rationale data-model-specification.md §5.1 already applies to every other
-- append-only log table in this schema (e.g. observability.CostLedger). Sharing is a genuine M:N
-- relationship between sessions and users, so it gets its own associative table
-- (ChatSessionShares) rather than a repeating-group column on ChatSessions - the same reasoning
-- that keeps hitl.ApprovalTasks' assignee rule off a single row. Role is NOT a ref.* categorical
-- FK: unlike every other categorical column in this schema, it is not a cross-cutting domain
-- concept read/joined by multiple components - it is two fixed, controller-enforced literal
-- values ("user"/"assistant", see WorkflowStudioChatMessageHttpRequest's own doc comment) that
-- originate entirely from this one chat endpoint's own wire contract, so it is constrained the
-- same lightweight way role-like free-text discriminators are constrained elsewhere in this
-- codebase (hitl.ApprovalTasks.Decision, for instance) rather than given a two-row ref table only
-- this schema would ever read.
--
-- CREATE SCHEMA must be the first statement in its batch in SQL Server, so this file opens with a
-- GO to end any implicit prior batch, then the schema creation in its own batch.

CREATE SCHEMA studio;
GO

-- Owned by: Web API Gateway (the same component that owns execution.* - see
-- WebApiGatewayDbContext.cs's own header, broadened by this chunk to also own studio.*).
-- TenantId is carried directly (not inferred transitively), making this the root-of-context table
-- for the Multi-Tenancy library's global query filter - the same "root table carries TenantId
-- directly, children do not" pattern execution.RunHistory already establishes for RunInputs/
-- RunOutputs. ProjectId/WorkflowId are both nullable: a session may be scoped to neither (ad hoc
-- authoring chat with no project/workflow context yet), either, or both - never a NOT NULL
-- assumption the real Console UI cannot always satisfy.
CREATE TABLE studio.ChatSessions (
    SessionId     UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId      UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId     UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    WorkflowId    UNIQUEIDENTIFIER NULL REFERENCES registry.WorkflowDefinitions(WorkflowId),
    OwnerUserId   UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    Title         NVARCHAR(200) NOT NULL,
    CreatedAt     DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt     DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    -- Backs IChatSessionStore.ListSessionsAsync's "sessions this caller owns, newest-UpdatedAt-
    -- first" query (component-technical-specification.md §8's own reader-interface indexing
    -- checklist: an index must match a real query plan, never exist speculatively).
    INDEX IX_ChatSessions_Tenant_Owner (TenantId, OwnerUserId),
    -- Backs a future "list sessions for this workflow" read and keeps the WorkflowId FK column
    -- itself indexed (data-model-specification.md's own "an unindexed FK on a frequently-joined
    -- column is a deadlock amplifier under load" guidance) - WorkflowId is nullable, so this index
    -- only ever helps the rows that actually carry one.
    INDEX IX_ChatSessions_Workflow (WorkflowId)
);

-- Owned by: Web API Gateway. 1:N child of ChatSessions, carrying no TenantId of its own - reached
-- only via ChatSessions' own navigation/SessionId FK, never a direct cross-tenant query, the same
-- "resolve through the tenant-filtered parent first" pattern execution.RunInputs/RunOutputs
-- already establish off execution.RunHistory. SequenceNumber (assigned by IChatSessionStore as
-- max+1 per session, never wall-clock-derived) is what lets message order survive even if two
-- appends landed within the same DATETIME2 tick or arrived slightly out of order.
CREATE TABLE studio.ChatMessages (
    MessageId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    SessionId      UNIQUEIDENTIFIER NOT NULL REFERENCES studio.ChatSessions(SessionId),
    SequenceNumber INT NOT NULL,
    Role           NVARCHAR(20) NOT NULL,
    Content        NVARCHAR(MAX) NOT NULL,
    CreatedAt      DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_ChatMessages_Session_Sequence UNIQUE (SessionId, SequenceNumber),
    -- Backs GetSessionAsync's "load every message for this session, in order" read - the single
    -- query this table exists to serve.
    INDEX IX_ChatMessages_Session (SessionId)
);

-- Owned by: Web API Gateway. The M:N associative table backing "can be shared to different team
-- members" - a composite primary key (no surrogate ShareId) because the relationship itself, not
-- any attribute of a single share event, is what every query here keys on (data-model-
-- specification.md §5's associative-table convention). SharedWithUserId is included so a reverse
-- lookup ("sessions shared with me") is a direct index seek, never a join requiring a second index.
CREATE TABLE studio.ChatSessionShares (
    SessionId        UNIQUEIDENTIFIER NOT NULL REFERENCES studio.ChatSessions(SessionId),
    SharedWithUserId UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    SharedAt         DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (SessionId, SharedWithUserId)
);
GO
