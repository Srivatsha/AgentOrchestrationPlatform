-- File: 0026_Studio_WorkflowCommentsSchemaAndTable.sql
-- Threaded review comments on a workflow, attachable to one graph node or to the workflow as a whole.
-- Additive only; the `studio` schema already exists (0020).
--
-- WHY NOT INSIDE THE GRAPH DOCUMENT: registry.WorkflowVersions rows are immutable and content-hashed,
-- so a comment stored there would mint a version (and change the hash) for a workflow whose behaviour
-- did not change - the same reasoning as studio.WorkflowLayouts (0021). Comments are collaboration
-- metadata, owned by the Gateway.
--
-- NodeId is the graph-document node id (opaque text, NOT a foreign key: nodes live inside a JSON
-- document, and a comment must survive its node being deleted - the UI shows it as "orphaned").
-- NULL NodeId = a comment on the workflow as a whole. Replies carry the parent's NodeId (the store
-- enforces it) and a thread is exactly one level deep: ParentCommentId always points at a root.
-- Resolution is a property of the thread root (ResolvedAt/ResolvedBy, NULL = open).
-- TenantId is carried directly so the Multi-Tenancy global query filter applies.

CREATE TABLE studio.WorkflowComments (
    CommentId        UNIQUEIDENTIFIER NOT NULL PRIMARY KEY DEFAULT NEWID(),
    WorkflowId       UNIQUEIDENTIFIER NOT NULL REFERENCES registry.WorkflowDefinitions(WorkflowId),
    TenantId         UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ParentCommentId  UNIQUEIDENTIFIER NULL REFERENCES studio.WorkflowComments(CommentId),
    NodeId           NVARCHAR(200) NULL,
    Body             NVARCHAR(4000) NOT NULL,
    AuthorId         UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt        DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    EditedAt         DATETIME2 NULL,
    ResolvedAt       DATETIME2 NULL,
    ResolvedBy       UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    CONSTRAINT CK_WorkflowComments_BodyNotBlank CHECK (LEN(LTRIM(RTRIM(Body))) > 0),
    -- The panel's only list query: all comments of one workflow in time order. Also covers the FK.
    INDEX IX_WorkflowComments_Workflow (WorkflowId, CreatedAt),
    -- Self-FK index: reply lookup and cascading thread delete.
    INDEX IX_WorkflowComments_Parent (ParentCommentId),
    INDEX IX_WorkflowComments_Tenant (TenantId)
);
GO
