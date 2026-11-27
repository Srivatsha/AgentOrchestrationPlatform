-- File: 0069_Connectors_ProjectConnectionLinks.sql
-- build-project-connections part A, work item A1 (owner, 2026-11-26; brief .claude/skills/build-project-connections/SKILL.md, sections D1, D5 (the CredentialKind column),
-- D9 SE-P06 with the SE-P17 wording). Numbered 0069 (master's last was 0068 when this was written; take the next free number at merge: the script is idempotent and
-- the file name is the only carrier). The carried-over data for existing usage is the separate script 0070 (A2).
--
-- WHAT THIS ADDS
--   connectors.ProjectConnectionLinks          One row per project (or "workflows outside a project", ProjectId NULL) per tenant connection. A link is a CONNECTION item
--                                              (it lives in connectors) that names a project. ApprovedRevisionId is the revision runs use (NULL = nothing approved yet,
--                                              which fails closed). Removing a link sets RemovedBy/RemovedAt (once, never cleared); a removed link frees its key.
--   connectors.ProjectConnectionLinkRevisions  Immutable revisions of a link: which login (a Credential asset plus a FROZEN COPY of its (target type, scope) pair) and which
--                                              data (All, or the listed operations). Creating a link, changing its login and changing its data are each a new Pending
--                                              revision that a second person approves. The frozen pair is what the Credential Broker issues (it never re-reads the asset),
--                                              so what the approver saw is exactly what runs use.
--   connectors.ProjectConnectionLinkOperations The operation keys a Selected revision grants. Only listed keys exist, so "an operation added to the connection later is NOT
--                                              granted" holds by construction.
--   assets.Assets.CredentialKind               UsernamePassword | Microsoft365App | ApiCredential, only on Credential assets (D5). NULL = "kind not stated".
--   security.TenantCredentialScopes.ProjectId  The project a login was added for (NULL for tenant logins); used only to authorise a later replace.
--
-- DECISIONS
--   * Categorical columns (Origin, ChangeKind, Status, DataScope, CredentialKind) use named CHECK constraints, as the whole connectors schema does (0045, 0054) and as the brief
--     D1 specifies, not new ref.* tables: the values are closed sets owned by the link state machine in the triggers below, not tenant data.
--   * Maker-checker is in the database (SE-P06). The INSERT trigger TR_ProjectConnectionLinkRevisions_InsertGuard accepts only Status = Pending with RequestedBy NOT NULL and
--     DecidedBy/DecidedAt NULL and refuses ChangeKind = CarriedOver. There is NO exception usable by a host principal: SESSION_CONTEXT is deliberately not used (SE-P17: any
--     principal can call sp_set_session_context, so a flag it sets proves nothing). Migration 0070 inserts the carried-over rows by DISABLE TRIGGER / ENABLE TRIGGER inside one
--     transaction; that needs ALTER on the table, which app_role, the Runner and the Broker principals do not have, and migrations run before the hosts start.
--     CK_ProjectConnectionLinkRevisions_Decision additionally requires DecidedBy <> RequestedBy on every Approved/Rejected/Superseded revision that is not CarriedOver.
--   * Revisions are immutable: TR_ProjectConnectionLinkRevisions_Immutable refuses a change to any content column and any status move except Pending -> Approved/Rejected/
--     Withdrawn and Approved -> Superseded; decision columns are written once; a Selected revision cannot be approved without operation rows; a revision of a removed link cannot
--     be approved. No ETag is needed.
--   * One open change per link (UX_..._OnePending), one Approved revision per link (UX_..._OneApproved), one live link per (tenant, connection, project) and one per
--     (tenant, connection) for ProjectId NULL (the two filtered unique indexes on the links table). The run-time lookup is one seek on those keys.
--   * TR_ProjectConnectionLinks_Guard: the project belongs to the link's tenant (no composite FK is possible without altering projects.Projects), identity columns never change,
--     RemovedBy/RemovedAt are set once, and a non-NULL ApprovedRevisionId names an Approved revision of the SAME link and tenant.
--   * The revision insert guard also checks the asset: same tenant, a Credential asset, its pair equal (case-insensitively, as scope names are compared everywhere) to the frozen
--     pair, and either tenant-level or in the link's own project. Pair PROVENANCE across projects (SE-P01) stays in the service and the Broker: it needs TenantCredentialScopes
--     and the connection's Active pair, a decision the database cannot make for the Broker's fresh read.
--   * No delete triggers: DELETE is denied to app_role and the runner role, and the owner-level cleanup script must remain able to remove a tenant's rows.
--
-- GRANTS. 0011 grants app_role SELECT, INSERT, UPDATE, DELETE on the whole connectors schema, so the three new tables inherit it; DENY overrides the schema grant:
--   links           app_role UPDATE only of ApprovedRevisionId, RemovedBy, RemovedAt (DENY UPDATE on every other column), DENY DELETE.
--   revisions       app_role UPDATE only of Status, DecidedBy, DecidedAt, DecisionComment (DENY UPDATE on every other column), DENY DELETE.
--   operations      app_role SELECT and INSERT only (DENY UPDATE, DELETE).
--   runner_restrictions (the Runner AND the Credential Broker principals, as in 0065): DENY INSERT, UPDATE, DELETE on all three, so they only read.
--   A column added to these tables later is updatable by app_role until a DENY names it; the triggers above still guard content.
--   CredentialKind: the Runner role gets DENY UPDATE; the Assets service writes it through app_role (the shared role has no per-service split in the assets schema).
--   TenantCredentialScopes.ProjectId: set at insert, never updated (DENY UPDATE to app_role).
--
-- ERROR NUMBERS (THROW), range 50500-50529, unused elsewhere. CHECK violations raise 547, unique violations 2627/2601, DENYs 229/230.
-- IDEMPOTENT: every statement is guarded (OBJECT_ID / COL_LENGTH / sys.indexes / CREATE OR ALTER), so the script is safe to run again.
-- REVERSE (manual): DROP the three tables (operations, revisions after dropping FK_ProjectConnectionLinks_ApprovedRevision, links); ALTER TABLE assets.Assets DROP CONSTRAINT
--   CK_Assets_CredentialKind, DROP COLUMN CredentialKind; ALTER TABLE security.TenantCredentialScopes DROP CONSTRAINT FK_TenantCredentialScopes_Project, DROP COLUMN ProjectId.

SET QUOTED_IDENTIFIER ON;
GO

-- ===================================================================================================================
-- connectors.ProjectConnectionLinks
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.ProjectConnectionLinks', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ProjectConnectionLinks (
        LinkId             UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ProjectConnectionLinks PRIMARY KEY CONSTRAINT DF_ProjectConnectionLinks_Id DEFAULT NEWID(),
        TenantId           UNIQUEIDENTIFIER NOT NULL,
        ConnectionId       UNIQUEIDENTIFIER NOT NULL,
        ProjectId          UNIQUEIDENTIFIER NULL CONSTRAINT FK_ProjectConnectionLinks_Project REFERENCES projects.Projects (ProjectId), -- NULL = workflows outside a project
        ApprovedRevisionId UNIQUEIDENTIFIER NULL, -- the revision runs use; composite FK added once the revisions table exists
        Origin             NVARCHAR(20)     NOT NULL CONSTRAINT DF_ProjectConnectionLinks_Origin DEFAULT N'Requested',
        CreatedBy          UNIQUEIDENTIFIER NULL CONSTRAINT FK_ProjectConnectionLinks_CreatedBy REFERENCES tenancy.Users (UserId), -- NULL only for CarriedOver
        CreatedAt          DATETIME2        NOT NULL CONSTRAINT DF_ProjectConnectionLinks_CreatedAt DEFAULT SYSUTCDATETIME(),
        RemovedBy          UNIQUEIDENTIFIER NULL CONSTRAINT FK_ProjectConnectionLinks_RemovedBy REFERENCES tenancy.Users (UserId),
        RemovedAt          DATETIME2        NULL,
        [RowVersion]       ROWVERSION       NOT NULL,
        CONSTRAINT FK_ProjectConnectionLinks_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT UQ_ProjectConnectionLinks_Tenant_Id UNIQUE (TenantId, LinkId), -- target of the composite tenant FK from the revisions
        CONSTRAINT CK_ProjectConnectionLinks_Origin CHECK (Origin IN (N'Requested', N'CarriedOver')),
        CONSTRAINT CK_ProjectConnectionLinks_CreatedBy CHECK (
            (Origin = N'Requested' AND CreatedBy IS NOT NULL) OR (Origin = N'CarriedOver' AND CreatedBy IS NULL)),
        CONSTRAINT CK_ProjectConnectionLinks_Removed CHECK (
            (RemovedAt IS NULL AND RemovedBy IS NULL) OR (RemovedAt IS NOT NULL AND RemovedBy IS NOT NULL))
    );
END
GO

-- One live link per (tenant, connection, project); the NULL project has its own key because a unique index treats NULLs as equal only within one index.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ProjectConnectionLinks_Live_Project' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinks'))
    CREATE UNIQUE INDEX UX_ProjectConnectionLinks_Live_Project ON connectors.ProjectConnectionLinks (TenantId, ConnectionId, ProjectId) WHERE RemovedAt IS NULL AND ProjectId IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ProjectConnectionLinks_Live_NoProject' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinks'))
    CREATE UNIQUE INDEX UX_ProjectConnectionLinks_Live_NoProject ON connectors.ProjectConnectionLinks (TenantId, ConnectionId) WHERE RemovedAt IS NULL AND ProjectId IS NULL;
GO

-- The project side's list (a project's links) and the FK index on ProjectId; the connection side's list is served by the two unique indexes (leading TenantId, ConnectionId).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProjectConnectionLinks_Project' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinks'))
    CREATE INDEX IX_ProjectConnectionLinks_Project ON connectors.ProjectConnectionLinks (ProjectId, TenantId) INCLUDE (ConnectionId, ApprovedRevisionId) WHERE ProjectId IS NOT NULL AND RemovedAt IS NULL;
GO

-- ===================================================================================================================
-- connectors.ProjectConnectionLinkRevisions
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ProjectConnectionLinkRevisions (
        RevisionId           UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ProjectConnectionLinkRevisions PRIMARY KEY CONSTRAINT DF_ProjectConnectionLinkRevisions_Id DEFAULT NEWID(),
        LinkId               UNIQUEIDENTIFIER NOT NULL,
        TenantId             UNIQUEIDENTIFIER NOT NULL, -- projection of the link's TenantId, kept equal by the composite FK
        RevisionNumber       INT              NOT NULL,
        ChangeKind           NVARCHAR(20)     NOT NULL,
        [Status]             NVARCHAR(20)     NOT NULL CONSTRAINT DF_ProjectConnectionLinkRevisions_Status DEFAULT N'Pending',
        CredentialAssetId    UNIQUEIDENTIFIER NULL CONSTRAINT FK_ProjectConnectionLinkRevisions_Asset REFERENCES assets.Assets (AssetId), -- also stops an asset delete as a backstop
        CredentialTargetType NVARCHAR(100)    NULL, -- FROZEN copy of the asset's pair at request time (the width of assets.Assets); a pointer only, never a secret
        CredentialScopeName  NVARCHAR(200)    NULL,
        DataScope            NVARCHAR(20)     NOT NULL,
        RequestedBy          UNIQUEIDENTIFIER NULL CONSTRAINT FK_ProjectConnectionLinkRevisions_RequestedBy REFERENCES tenancy.Users (UserId), -- NULL only for CarriedOver
        RequestedAt          DATETIME2        NOT NULL CONSTRAINT DF_ProjectConnectionLinkRevisions_RequestedAt DEFAULT SYSUTCDATETIME(),
        DecidedBy            UNIQUEIDENTIFIER NULL CONSTRAINT FK_ProjectConnectionLinkRevisions_DecidedBy REFERENCES tenancy.Users (UserId),
        DecidedAt            DATETIME2        NULL,
        DecisionComment      NVARCHAR(1000)   NULL,
        [RowVersion]         ROWVERSION       NOT NULL,
        CONSTRAINT FK_ProjectConnectionLinkRevisions_Link FOREIGN KEY (TenantId, LinkId) REFERENCES connectors.ProjectConnectionLinks (TenantId, LinkId),
        CONSTRAINT UQ_ProjectConnectionLinkRevisions_Number UNIQUE (LinkId, RevisionNumber),
        CONSTRAINT UQ_ProjectConnectionLinkRevisions_Link_Id UNIQUE (LinkId, RevisionId),     -- target of ProjectConnectionLinks.ApprovedRevisionId
        CONSTRAINT UQ_ProjectConnectionLinkRevisions_Tenant_Id UNIQUE (TenantId, RevisionId), -- target of the operations' composite tenant FK
        CONSTRAINT CK_ProjectConnectionLinkRevisions_Number CHECK (RevisionNumber >= 1),
        CONSTRAINT CK_ProjectConnectionLinkRevisions_ChangeKind CHECK (ChangeKind IN (N'Create', N'ChangeLogin', N'ChangeData', N'ChangeLoginAndData', N'CarriedOver')),
        CONSTRAINT CK_ProjectConnectionLinkRevisions_Status CHECK ([Status] IN (N'Pending', N'Approved', N'Superseded', N'Rejected', N'Withdrawn')),
        CONSTRAINT CK_ProjectConnectionLinkRevisions_DataScope CHECK (DataScope IN (N'All', N'Selected')),
        -- Both pair columns or neither, and present exactly when the asset is.
        CONSTRAINT CK_ProjectConnectionLinkRevisions_Pair CHECK (
            (CredentialAssetId IS NULL AND CredentialTargetType IS NULL AND CredentialScopeName IS NULL)
         OR (CredentialAssetId IS NOT NULL AND CredentialTargetType IS NOT NULL AND CredentialScopeName IS NOT NULL)),
        -- Maker-checker in the database (SE-P06): an Approved or Rejected revision that is not CarriedOver has a decider other than its requester.
        CONSTRAINT CK_ProjectConnectionLinkRevisions_Decision CHECK (
            (ChangeKind = N'CarriedOver' AND [Status] IN (N'Approved', N'Superseded') AND RequestedBy IS NULL AND DecidedBy IS NULL AND DecidedAt IS NOT NULL)
         OR (ChangeKind <> N'CarriedOver' AND RequestedBy IS NOT NULL AND (
                ([Status] = N'Pending' AND DecidedBy IS NULL AND DecidedAt IS NULL)
             OR ([Status] = N'Withdrawn' AND DecidedAt IS NOT NULL)
             OR ([Status] IN (N'Approved', N'Rejected', N'Superseded') AND DecidedBy IS NOT NULL AND DecidedAt IS NOT NULL AND DecidedBy <> RequestedBy)))),
        CONSTRAINT CK_ProjectConnectionLinkRevisions_Comment CHECK ([Status] <> N'Pending' OR DecisionComment IS NULL)
    );
END
GO

-- The pointer from a link to the revision runs use: composite so the revision must belong to this link (MATCH SIMPLE: NULL skips the check).
IF OBJECT_ID(N'connectors.FK_ProjectConnectionLinks_ApprovedRevision', N'F') IS NULL
    ALTER TABLE connectors.ProjectConnectionLinks ADD CONSTRAINT FK_ProjectConnectionLinks_ApprovedRevision
        FOREIGN KEY (LinkId, ApprovedRevisionId) REFERENCES connectors.ProjectConnectionLinkRevisions (LinkId, RevisionId);
GO

-- One open change per link; one Approved revision per link (SE-P06).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ProjectConnectionLinkRevisions_OnePending' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions'))
    CREATE UNIQUE INDEX UX_ProjectConnectionLinkRevisions_OnePending ON connectors.ProjectConnectionLinkRevisions (LinkId) WHERE [Status] = N'Pending';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ProjectConnectionLinkRevisions_OneApproved' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions'))
    CREATE UNIQUE INDEX UX_ProjectConnectionLinkRevisions_OneApproved ON connectors.ProjectConnectionLinkRevisions (LinkId) WHERE [Status] = N'Approved';
GO

-- The approvals queue (pending revisions of a tenant, newest first).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProjectConnectionLinkRevisions_PendingQueue' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions'))
    CREATE INDEX IX_ProjectConnectionLinkRevisions_PendingQueue ON connectors.ProjectConnectionLinkRevisions (TenantId, RequestedAt DESC) INCLUDE (LinkId) WHERE [Status] = N'Pending';
GO

-- "Which links use this asset" (the asset lock check of D7 and the usage route) and the FK index on CredentialAssetId.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProjectConnectionLinkRevisions_Asset' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions'))
    CREATE INDEX IX_ProjectConnectionLinkRevisions_Asset ON connectors.ProjectConnectionLinkRevisions (CredentialAssetId) INCLUDE (LinkId, [Status]) WHERE CredentialAssetId IS NOT NULL;
GO

-- "Which links use this PAIR" (SE-P01 alsoReaches, SE-P02 and SE-P05 binding reader, SE-P07): Pending and Approved revisions only.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProjectConnectionLinkRevisions_Pair' AND object_id = OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions'))
    CREATE INDEX IX_ProjectConnectionLinkRevisions_Pair ON connectors.ProjectConnectionLinkRevisions (TenantId, CredentialTargetType, CredentialScopeName) INCLUDE (LinkId, [Status])
        WHERE CredentialScopeName IS NOT NULL AND [Status] IN (N'Pending', N'Approved');
GO

-- ===================================================================================================================
-- connectors.ProjectConnectionLinkOperations
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.ProjectConnectionLinkOperations', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ProjectConnectionLinkOperations (
        RevisionId   UNIQUEIDENTIFIER NOT NULL,
        TenantId     UNIQUEIDENTIFIER NOT NULL,
        OperationKey NVARCHAR(200)    NOT NULL,
        CONSTRAINT PK_ProjectConnectionLinkOperations PRIMARY KEY (RevisionId, OperationKey),
        CONSTRAINT FK_ProjectConnectionLinkOperations_Revision FOREIGN KEY (TenantId, RevisionId) REFERENCES connectors.ProjectConnectionLinkRevisions (TenantId, RevisionId),
        CONSTRAINT CK_ProjectConnectionLinkOperations_Key CHECK (LEN(OperationKey) BETWEEN 1 AND 200)
    );
END
GO

-- ===================================================================================================================
-- Triggers
-- ===================================================================================================================

-- The link: its project belongs to its tenant, identity never changes, removal is set once, and the approved pointer names an Approved revision of THIS link.
CREATE OR ALTER TRIGGER connectors.TR_ProjectConnectionLinks_Guard
ON connectors.ProjectConnectionLinks
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(LinkId) AND EXISTS (SELECT 1 FROM deleted)
        THROW 50500, 'connectors.ProjectConnectionLinks: the link id cannot change.', 1;

    IF EXISTS (SELECT 1 FROM inserted i INNER JOIN projects.Projects p ON p.ProjectId = i.ProjectId WHERE p.TenantId <> i.TenantId)
        THROW 50501, 'connectors.ProjectConnectionLinks: the project belongs to another tenant.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.LinkId = d.LinkId
        WHERE EXISTS (SELECT d.TenantId, d.ConnectionId, d.ProjectId, d.Origin, d.CreatedBy, d.CreatedAt EXCEPT SELECT i.TenantId, i.ConnectionId, i.ProjectId, i.Origin, i.CreatedBy, i.CreatedAt))
        THROW 50502, 'connectors.ProjectConnectionLinks: tenant, connection, project, origin and creator cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.LinkId = d.LinkId
        WHERE d.RemovedAt IS NOT NULL AND EXISTS (SELECT d.RemovedBy, d.RemovedAt EXCEPT SELECT i.RemovedBy, i.RemovedAt))
        THROW 50503, 'connectors.ProjectConnectionLinks: a removal is set once and never cleared.', 1;

    -- Only rows whose pointer is new or changed are checked, so a removal of a link whose Approved revision was later superseded elsewhere is not blocked.
    IF EXISTS (
        SELECT 1
        FROM inserted i
        LEFT JOIN deleted d ON d.LinkId = i.LinkId
        WHERE i.ApprovedRevisionId IS NOT NULL
          AND (d.LinkId IS NULL OR EXISTS (SELECT i.ApprovedRevisionId EXCEPT SELECT d.ApprovedRevisionId))
          AND NOT EXISTS (
                SELECT 1 FROM connectors.ProjectConnectionLinkRevisions r
                WHERE r.RevisionId = i.ApprovedRevisionId AND r.LinkId = i.LinkId AND r.TenantId = i.TenantId AND r.[Status] = N'Approved'))
        THROW 50504, 'connectors.ProjectConnectionLinks: ApprovedRevisionId must name an Approved revision of this link.', 1;
END;
GO

-- SE-P06 / SE-P17: a revision is inserted only as a Pending request by a named requester. No principal can insert an Approved, Rejected or CarriedOver row; migration 0070
-- is the only writer of CarriedOver rows and it disables this trigger for the length of its own transaction (ALTER on the table is required to do so).
CREATE OR ALTER TRIGGER connectors.TR_ProjectConnectionLinkRevisions_InsertGuard
ON connectors.ProjectConnectionLinkRevisions
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE i.[Status] <> N'Pending' OR i.RequestedBy IS NULL OR i.DecidedBy IS NOT NULL OR i.DecidedAt IS NOT NULL OR i.DecisionComment IS NOT NULL OR i.ChangeKind = N'CarriedOver')
        THROW 50510, 'connectors.ProjectConnectionLinkRevisions: a revision must be inserted as a Pending request with a requester and no decision.', 1;

    IF EXISTS (SELECT 1 FROM inserted i INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = i.LinkId WHERE l.RemovedAt IS NOT NULL)
        THROW 50511, 'connectors.ProjectConnectionLinkRevisions: a removed link takes no new revision.', 1;

    -- The asset: same tenant, a Credential asset, the frozen pair equals the asset's pair (scope names compare case-insensitively), tenant-level or in the link's own project.
    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = i.LinkId
        WHERE i.CredentialAssetId IS NOT NULL
          AND NOT EXISTS (
                SELECT 1 FROM assets.Assets a
                WHERE a.AssetId = i.CredentialAssetId AND a.TenantId = i.TenantId AND a.AssetTypeId = 5
                  AND a.CredentialTargetType COLLATE Latin1_General_CI_AS = i.CredentialTargetType COLLATE Latin1_General_CI_AS
                  AND a.CredentialScopeName COLLATE Latin1_General_CI_AS = i.CredentialScopeName COLLATE Latin1_General_CI_AS
                  AND (a.ProjectId IS NULL OR a.ProjectId = l.ProjectId)))
        THROW 50512, 'connectors.ProjectConnectionLinkRevisions: the login must be a Credential asset of this tenant, tenant-level or of the link''s project, with exactly the frozen pair.', 1;
END;
GO

-- Immutability and the state machine of a revision (D1). Allowed status moves: Pending -> Approved, Rejected, Withdrawn and Approved -> Superseded.
CREATE OR ALTER TRIGGER connectors.TR_ProjectConnectionLinkRevisions_Immutable
ON connectors.ProjectConnectionLinkRevisions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(RevisionId)
        THROW 50520, 'connectors.ProjectConnectionLinkRevisions: the revision id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE EXISTS (
            SELECT d.LinkId, d.TenantId, d.RevisionNumber, d.ChangeKind, d.CredentialAssetId, CONVERT(VARBINARY(MAX), d.CredentialTargetType), CONVERT(VARBINARY(MAX), d.CredentialScopeName),
                   d.DataScope, d.RequestedBy, d.RequestedAt
            EXCEPT
            SELECT i.LinkId, i.TenantId, i.RevisionNumber, i.ChangeKind, i.CredentialAssetId, CONVERT(VARBINARY(MAX), i.CredentialTargetType), CONVERT(VARBINARY(MAX), i.CredentialScopeName),
                   i.DataScope, i.RequestedBy, i.RequestedAt))
        THROW 50521, 'connectors.ProjectConnectionLinkRevisions: the content of a revision (login, data scope, requester, kind) cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.[Status] <> i.[Status]
          AND NOT ((d.[Status] = N'Pending' AND i.[Status] IN (N'Approved', N'Rejected', N'Withdrawn')) OR (d.[Status] = N'Approved' AND i.[Status] = N'Superseded')))
        THROW 50522, 'connectors.ProjectConnectionLinkRevisions: illegal status transition.', 1;

    -- The decision is written when the revision leaves Pending and never again.
    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.[Status] <> N'Pending'
          AND EXISTS (SELECT d.DecidedBy, d.DecidedAt, CONVERT(VARBINARY(MAX), d.DecisionComment) EXCEPT SELECT i.DecidedBy, i.DecidedAt, CONVERT(VARBINARY(MAX), i.DecisionComment)))
        THROW 50523, 'connectors.ProjectConnectionLinkRevisions: a decision cannot be changed.', 1;

    -- A Selected revision cannot be approved without at least one operation row.
    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.[Status] = N'Pending' AND i.[Status] = N'Approved' AND i.DataScope = N'Selected'
          AND NOT EXISTS (SELECT 1 FROM connectors.ProjectConnectionLinkOperations o WHERE o.RevisionId = i.RevisionId))
        THROW 50524, 'connectors.ProjectConnectionLinkRevisions: a Selected revision needs at least one operation before it can be approved.', 1;

    -- A revision of a removed link cannot be approved (removal withdraws the pending revision in the same transaction).
    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = i.LinkId
        WHERE d.[Status] = N'Pending' AND i.[Status] = N'Approved' AND l.RemovedAt IS NOT NULL)
        THROW 50525, 'connectors.ProjectConnectionLinkRevisions: a removed link cannot gain an approved revision.', 1;
END;
GO

-- Operation rows exist only for a Selected, still Pending revision and are never updated.
CREATE OR ALTER TRIGGER connectors.TR_ProjectConnectionLinkOperations_Guard
ON connectors.ProjectConnectionLinkOperations
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted)
        THROW 50530, 'connectors.ProjectConnectionLinkOperations: operation rows are never updated.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.RevisionId = i.RevisionId
        WHERE r.DataScope <> N'Selected' OR r.[Status] <> N'Pending')
        THROW 50531, 'connectors.ProjectConnectionLinkOperations: operations belong only to a Selected revision that is still Pending.', 1;
END;
GO

-- ===================================================================================================================
-- assets.Assets.CredentialKind (D5)
-- ===================================================================================================================
IF COL_LENGTH(N'assets.Assets', N'CredentialKind') IS NULL
    ALTER TABLE assets.Assets ADD CredentialKind NVARCHAR(30) NULL;
GO

IF OBJECT_ID(N'assets.CK_Assets_CredentialKind', N'C') IS NULL
    ALTER TABLE assets.Assets WITH CHECK ADD CONSTRAINT CK_Assets_CredentialKind CHECK (
        CredentialKind IS NULL OR (AssetTypeId = 5 AND CredentialKind IN (N'UsernamePassword', N'Microsoft365App', N'ApiCredential')));
GO

-- ===================================================================================================================
-- security.TenantCredentialScopes.ProjectId (D1)
-- ===================================================================================================================
IF COL_LENGTH(N'security.TenantCredentialScopes', N'ProjectId') IS NULL
    ALTER TABLE security.TenantCredentialScopes ADD ProjectId UNIQUEIDENTIFIER NULL CONSTRAINT FK_TenantCredentialScopes_Project REFERENCES projects.Projects (ProjectId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TenantCredentialScopes_Project' AND object_id = OBJECT_ID(N'security.TenantCredentialScopes'))
    CREATE INDEX IX_TenantCredentialScopes_Project ON security.TenantCredentialScopes (ProjectId) WHERE ProjectId IS NOT NULL;
GO

-- ===================================================================================================================
-- Grants and restrictions
-- ===================================================================================================================
IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
BEGIN
    DENY DELETE ON connectors.ProjectConnectionLinks TO app_role;
    DENY UPDATE ON connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy, CreatedAt) TO app_role;

    DENY DELETE ON connectors.ProjectConnectionLinkRevisions TO app_role;
    DENY UPDATE ON connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, CredentialAssetId, CredentialTargetType, CredentialScopeName,
                                                              DataScope, RequestedBy, RequestedAt) TO app_role;

    DENY UPDATE, DELETE ON connectors.ProjectConnectionLinkOperations TO app_role;

    DENY UPDATE ON security.TenantCredentialScopes (ProjectId) TO app_role;
END
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON connectors.ProjectConnectionLinks TO runner_restrictions;
    DENY INSERT, UPDATE, DELETE ON connectors.ProjectConnectionLinkRevisions TO runner_restrictions;
    DENY INSERT, UPDATE, DELETE ON connectors.ProjectConnectionLinkOperations TO runner_restrictions;
    DENY UPDATE ON assets.Assets (CredentialKind) TO runner_restrictions;
    DENY UPDATE ON security.TenantCredentialScopes (ProjectId) TO runner_restrictions;
END
GO
