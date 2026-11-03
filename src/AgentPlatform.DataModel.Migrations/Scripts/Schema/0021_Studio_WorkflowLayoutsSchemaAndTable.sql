-- File: 0021_Studio_WorkflowLayoutsSchemaAndTable.sql
-- Persists the Studio canvas's hand-dragged node positions per workflow, so a layout the author
-- arranged survives a reload. Additive only; the `studio` schema already exists (0020).
--
-- WHY THIS IS A SEPARATE TABLE AND NOT PART OF THE GRAPH DOCUMENT: registry.WorkflowVersions rows
-- are immutable once Status leaves 'Draft' and are content-hashed (0003_Registry.sql). Node x/y is a
-- pure presentation concern - the runner never reads it - so if positions lived inside the versioned
-- graph document, nudging one box would mint a brand-new version and change the content hash of a
-- workflow whose behaviour did not change. Keeping layout here means moving a box never creates a
-- version, and the registry's wire contract (GraphNodeHttpDto has no x/y) stays untouched.
--
-- One row per workflow (PK = WorkflowId): the layout is a property of the workflow, shared by every
-- author in the tenant; UpdatedBy records who last changed it. TenantId is carried directly so the
-- Multi-Tenancy global query filter applies, the same root-table pattern studio.ChatSessions uses.
-- LayoutJson is a {"nodeId":{"x":..,"y":..}} object: it is an opaque, always-read-and-written-whole
-- blob keyed by graph-document node ids (not a relationship any query joins on), so a JSON column is
-- the right shape rather than a node-per-row child table.

CREATE TABLE studio.WorkflowLayouts (
    WorkflowId  UNIQUEIDENTIFIER NOT NULL PRIMARY KEY REFERENCES registry.WorkflowDefinitions(WorkflowId),
    TenantId    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    LayoutJson  NVARCHAR(MAX) NOT NULL,
    Direction   NVARCHAR(20) NOT NULL CONSTRAINT DF_WorkflowLayouts_Direction DEFAULT 'horizontal',
    UpdatedAt   DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedBy   UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CONSTRAINT CK_WorkflowLayouts_Direction CHECK (Direction IN ('horizontal', 'vertical')),
    CONSTRAINT CK_WorkflowLayouts_LayoutJson CHECK (ISJSON(LayoutJson) = 1),
    INDEX IX_WorkflowLayouts_Tenant (TenantId)
);
GO
