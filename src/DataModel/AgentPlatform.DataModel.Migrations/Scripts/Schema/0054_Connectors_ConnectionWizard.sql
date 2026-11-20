-- File: 0054_Connectors_ConnectionWizard.sql
-- build-connection-wizard part A2 (deliverables 1 and 2, threat model docs/architecture/threat-models/connection-wizard.md sections 5.4 and 5.5; controls W16, W17, W18, W19).
-- PROVISIONAL NUMBER: the file name is the only thing that carries the number, so taking the next free number at merge time is a rename (the script is idempotent).
--
-- WHAT THIS ADDS
--   connectors.ConnectorDefinitions.OwnerConnectionId   a definition the WIZARD generated belongs to exactly one connection. NULL = a legacy, possibly shared definition (unchanged
--                                          behaviour: its own publish route, its own activation route). Set once (NULL to a connection of the same definition and tenant), never changed.
--   connectors.ConnectionDraftContributors every user who saved any part of a Draft revision (the revision row itself, the wizard save, the owned definition's Draft version). The
--                                          approver of a connection must not appear here (5.5 point 3). Filled by triggers, so a legacy-route save is recorded too.
--   connectors.DefinitionDraftContributors every user who INSERTED or UPDATED a Draft version of an OWNED definition, whether or not the connection has a Draft revision (WA-F01). The approval
--                                          refuses anyone listed for the submitted definition version as well as anyone listed for the submitted revision. Filled by an AFTER INSERT, UPDATE trigger.
--   connectors.ConnectionSubmissions       one approval request per connection: the Draft revision, the owned definition's Draft version (NULL when the definition did not change),
--                                          the SHA-256 of the manifest and of the revision content as submitted, the submitter and the decision. At most one Pending per connection.
--                                          Any later save of the Draft revision or of the owned Draft version marks a Pending submission Superseded (trigger).
--   connectors.SpecImportJobs              the Runner-only fetch of an OpenAPI or Postman document by URL (5.4): request row, claim, metadata-only proposal. No raw document is stored and
--                                          the source URL is cleared when the job finishes.
--   Triggers: TR_ConnectionRevisions_Wizard (record contributors, supersede, REFUSE an activator who is a contributor: SQL backstop of the one-approval rule),
--             TR_ConnectorDefinitionVersions_Wizard (record contributors and supersede for an owned definition), TR_ConnectorDefinitions_OwnerGuard (owner set once and consistent),
--             TR_ConnectionSubmissions_Guard (identity immutable, forward-only status, Approved only by a decider who is neither submitter nor contributor).
--
-- GRANTS: app_role SELECT, INSERT, DELETE on SpecImportJobs and UPDATE of nothing (the Runner owns the result columns); SELECT and INSERT on contributors; SELECT, INSERT and UPDATE of
-- (Status, DecidedBy, DecidedAt) on submissions. runner_restrictions: DENY INSERT and DELETE on SpecImportJobs, DENY INSERT, UPDATE, DELETE on submissions and contributors (the Runner
-- reads at most). platform_api_restrictions: DENY UPDATE on the Runner-owned result columns of SpecImportJobs (the Platform API never writes a proposal: it reads one).
--
-- THROW numbers 50490-50497 are used here. (WA-F01 revision: the table DefinitionDraftContributors and the wider triggers 50494/50495 were added in place; this script is unmerged and idempotent.) Idempotent: OBJECT_ID and name guards, CREATE OR ALTER TRIGGER.
-- REVERSE: DROP TABLE connectors.DefinitionDraftContributors; DROP TABLE connectors.SpecImportJobs; DROP TABLE connectors.ConnectionSubmissions; DROP TABLE connectors.ConnectionDraftContributors;
--          DROP TRIGGER connectors.TR_ConnectionRevisions_Wizard; DROP TRIGGER connectors.TR_ConnectorDefinitionVersions_Wizard; DROP TRIGGER connectors.TR_ConnectorDefinitions_OwnerGuard;
--          ALTER TABLE connectors.ConnectorDefinitions DROP COLUMN OwnerConnectionId (after dropping its index and foreign key).

-- ===================================================================================================================
-- connectors.ConnectorDefinitions.OwnerConnectionId
-- ===================================================================================================================
IF COL_LENGTH(N'connectors.ConnectorDefinitions', N'OwnerConnectionId') IS NULL
    ALTER TABLE connectors.ConnectorDefinitions ADD OwnerConnectionId UNIQUEIDENTIFIER NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_ConnectorDefinitions_OwnerConnection')
    ALTER TABLE connectors.ConnectorDefinitions ADD CONSTRAINT FK_ConnectorDefinitions_OwnerConnection
        FOREIGN KEY (TenantId, OwnerConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ConnectorDefinitions_OwnerConnection' AND object_id = OBJECT_ID(N'connectors.ConnectorDefinitions'))
    EXEC (N'CREATE UNIQUE INDEX UX_ConnectorDefinitions_OwnerConnection ON connectors.ConnectorDefinitions (OwnerConnectionId) WHERE OwnerConnectionId IS NOT NULL');
GO

-- ===================================================================================================================
-- connectors.DefinitionDraftContributors (WA-F01)
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.DefinitionDraftContributors', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.DefinitionDraftContributors (
        TenantId            UNIQUEIDENTIFIER NOT NULL,
        DefinitionId        UNIQUEIDENTIFIER NOT NULL,
        DefinitionVersionId UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_DefinitionDraftContributors_Version REFERENCES connectors.ConnectorDefinitionVersions (DefinitionVersionId) ON DELETE CASCADE,
        UserId              UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_DefinitionDraftContributors_User REFERENCES tenancy.Users (UserId),
        FirstSavedAt        DATETIME2        NOT NULL CONSTRAINT DF_DefinitionDraftContributors_At DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_DefinitionDraftContributors PRIMARY KEY (DefinitionVersionId, UserId)
    );
END
GO

-- The owner is set once, from NULL, to a connection of the same tenant whose definition is THIS definition; it never changes or clears.
CREATE OR ALTER TRIGGER connectors.TR_ConnectorDefinitions_OwnerGuard
ON connectors.ConnectorDefinitions
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.DefinitionId = d.DefinitionId
               WHERE d.OwnerConnectionId IS NOT NULL AND (i.OwnerConnectionId IS NULL OR i.OwnerConnectionId <> d.OwnerConnectionId))
        THROW 50490, 'connectors.ConnectorDefinitions: the owner connection of a definition cannot change or be cleared.', 1;

    IF EXISTS (SELECT 1 FROM inserted i
               WHERE i.OwnerConnectionId IS NOT NULL
                 AND NOT EXISTS (SELECT 1 FROM connectors.Connections c WHERE c.ConnectionId = i.OwnerConnectionId AND c.TenantId = i.TenantId AND c.DefinitionId = i.DefinitionId))
        THROW 50491, 'connectors.ConnectorDefinitions: the owner connection must be a connection of this tenant that binds this definition.', 1;

    -- WA-F01: when a definition BECOMES owned (owner NULL to set), whoever authored its current Draft version is recorded as a contributor to that version (it was written before the owner was set).
    -- Only the rows whose owner changed are read, so ordinary definition inserts and updates do not scan the versions table.
    INSERT INTO connectors.DefinitionDraftContributors (TenantId, DefinitionId, DefinitionVersionId, UserId)
    SELECT v.TenantId, v.DefinitionId, v.DefinitionVersionId, v.AuthoredBy
    FROM inserted i
    INNER JOIN deleted d ON d.DefinitionId = i.DefinitionId AND d.OwnerConnectionId IS NULL
    INNER JOIN connectors.ConnectorDefinitionVersions v ON v.DefinitionId = i.DefinitionId AND v.Status = N'Draft'
    WHERE i.OwnerConnectionId IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM connectors.DefinitionDraftContributors c WHERE c.DefinitionVersionId = v.DefinitionVersionId AND c.UserId = v.AuthoredBy);
END;
GO

-- ===================================================================================================================
-- connectors.ConnectionDraftContributors
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.ConnectionDraftContributors', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ConnectionDraftContributors (
        TenantId     UNIQUEIDENTIFIER NOT NULL,
        ConnectionId UNIQUEIDENTIFIER NOT NULL,
        RevisionId   UNIQUEIDENTIFIER NOT NULL,
        UserId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectionDraftContributors_User REFERENCES tenancy.Users (UserId),
        FirstSavedAt DATETIME2        NOT NULL CONSTRAINT DF_ConnectionDraftContributors_At DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_ConnectionDraftContributors PRIMARY KEY (RevisionId, UserId),
        -- ON DELETE CASCADE: a Draft revision may still be deleted (the revision trigger refuses every other status); its contributor rows go with it, so this table never blocks that rule.
        CONSTRAINT FK_ConnectionDraftContributors_Revision FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId) ON DELETE CASCADE,
        CONSTRAINT FK_ConnectionDraftContributors_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId)
    );
END
GO

IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_ConnectionDraftContributors_Revision' AND delete_referential_action = 0)
BEGIN
    ALTER TABLE connectors.ConnectionDraftContributors DROP CONSTRAINT FK_ConnectionDraftContributors_Revision;
    ALTER TABLE connectors.ConnectionDraftContributors ADD CONSTRAINT FK_ConnectionDraftContributors_Revision
        FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId) ON DELETE CASCADE;
END
GO

-- ===================================================================================================================
-- connectors.ConnectionSubmissions
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.ConnectionSubmissions', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ConnectionSubmissions (
        SubmissionId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ConnectionSubmissions PRIMARY KEY CONSTRAINT DF_ConnectionSubmissions_Id DEFAULT NEWID(),
        TenantId            UNIQUEIDENTIFIER NOT NULL,
        ConnectionId        UNIQUEIDENTIFIER NOT NULL,
        RevisionId          UNIQUEIDENTIFIER NOT NULL,
        DefinitionVersionId UNIQUEIDENTIFIER NULL CONSTRAINT FK_ConnectionSubmissions_DefinitionVersion REFERENCES connectors.ConnectorDefinitionVersions (DefinitionVersionId),
        ManifestSha256      CHAR(64)         NOT NULL,
        RevisionSha256      CHAR(64)         NOT NULL,
        SubmittedBy         UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectionSubmissions_SubmittedBy REFERENCES tenancy.Users (UserId),
        SubmittedAt         DATETIME2        NOT NULL CONSTRAINT DF_ConnectionSubmissions_At DEFAULT SYSUTCDATETIME(),
        Status              NVARCHAR(12)     NOT NULL CONSTRAINT DF_ConnectionSubmissions_Status DEFAULT N'Pending',
        DecidedBy           UNIQUEIDENTIFIER NULL CONSTRAINT FK_ConnectionSubmissions_DecidedBy REFERENCES tenancy.Users (UserId),
        DecidedAt           DATETIME2        NULL,
        CONSTRAINT FK_ConnectionSubmissions_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT FK_ConnectionSubmissions_Revision FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId),
        CONSTRAINT CK_ConnectionSubmissions_Status CHECK (Status IN (N'Pending', N'Approved', N'Superseded', N'Withdrawn')),
        CONSTRAINT CK_ConnectionSubmissions_Decision CHECK (
            (Status = N'Pending' AND DecidedBy IS NULL AND DecidedAt IS NULL)
            OR (Status <> N'Pending' AND DecidedBy IS NOT NULL AND DecidedAt IS NOT NULL)),
        CONSTRAINT CK_ConnectionSubmissions_ApproverNotSubmitter CHECK (Status <> N'Approved' OR DecidedBy <> SubmittedBy)
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ConnectionSubmissions_OnePending' AND object_id = OBJECT_ID(N'connectors.ConnectionSubmissions'))
    EXEC (N'CREATE UNIQUE INDEX UX_ConnectionSubmissions_OnePending ON connectors.ConnectionSubmissions (ConnectionId) WHERE Status = N''Pending''');
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ConnectionSubmissions_Revision' AND object_id = OBJECT_ID(N'connectors.ConnectionSubmissions'))
    CREATE INDEX IX_ConnectionSubmissions_Revision ON connectors.ConnectionSubmissions (RevisionId, Status);
GO

-- Identity and hashes never change; Status moves only out of Pending; Approved needs a decider who is neither the submitter nor a contributor (backstop of the service rule).
CREATE OR ALTER TRIGGER connectors.TR_ConnectionSubmissions_Guard
ON connectors.ConnectionSubmissions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(SubmissionId) OR UPDATE(TenantId) OR UPDATE(ConnectionId) OR UPDATE(RevisionId) OR UPDATE(DefinitionVersionId)
       OR UPDATE(ManifestSha256) OR UPDATE(RevisionSha256) OR UPDATE(SubmittedBy) OR UPDATE(SubmittedAt)
        THROW 50492, 'connectors.ConnectionSubmissions: only the status and the decision can change.', 1;

    IF EXISTS (SELECT 1 FROM deleted d INNER JOIN inserted i ON i.SubmissionId = d.SubmissionId WHERE d.Status <> N'Pending' AND (i.Status <> d.Status OR ISNULL(i.DecidedBy, '00000000-0000-0000-0000-000000000000') <> ISNULL(d.DecidedBy, '00000000-0000-0000-0000-000000000000')))
        THROW 50493, 'connectors.ConnectionSubmissions: a decided submission cannot change.', 1;

    IF EXISTS (SELECT 1 FROM inserted i
               WHERE i.Status = N'Approved'
                 AND (EXISTS (SELECT 1 FROM connectors.ConnectionDraftContributors c WHERE c.RevisionId = i.RevisionId AND c.UserId = i.DecidedBy)
                      OR EXISTS (SELECT 1 FROM connectors.DefinitionDraftContributors v WHERE v.DefinitionVersionId = i.DefinitionVersionId AND v.UserId = i.DecidedBy)))
        THROW 50494, 'connectors.ConnectionSubmissions: a contributor to the connection cannot approve it.', 1;
END;
GO

-- ===================================================================================================================
-- Triggers on the revision and the definition version: contributors, supersede, activation backstop
-- ===================================================================================================================
-- Recording is done here (not only in code) so a legacy-route save of the Draft revision is a contribution too.
CREATE OR ALTER TRIGGER connectors.TR_ConnectionRevisions_Wizard
ON connectors.ConnectionRevisions
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    -- Contributor: whoever last saved a Draft (insert, or an update that leaves it a Draft).
    INSERT INTO connectors.ConnectionDraftContributors (TenantId, ConnectionId, RevisionId, UserId)
    SELECT i.TenantId, i.ConnectionId, i.RevisionId, i.AuthoredBy
    FROM inserted i
    WHERE i.Status = N'Draft'
      AND NOT EXISTS (SELECT 1 FROM connectors.ConnectionDraftContributors c WHERE c.RevisionId = i.RevisionId AND c.UserId = i.AuthoredBy);

    -- A save of a Draft (Draft stays Draft) supersedes a Pending submission of that revision.
    UPDATE s SET Status = N'Superseded', DecidedBy = s.SubmittedBy, DecidedAt = SYSUTCDATETIME()
    FROM connectors.ConnectionSubmissions s
    INNER JOIN inserted i ON i.RevisionId = s.RevisionId
    INNER JOIN deleted d ON d.RevisionId = i.RevisionId
    WHERE s.Status = N'Pending' AND i.Status = N'Draft' AND d.Status = N'Draft';

    -- Backstop of the one-approval rule: the activator of a revision cannot be one of its contributors.
    IF EXISTS (SELECT 1 FROM inserted i INNER JOIN deleted d ON d.RevisionId = i.RevisionId
               WHERE i.Status = N'Active' AND d.Status = N'Draft' AND i.ActivatedBy IS NOT NULL
                 AND (EXISTS (SELECT 1 FROM connectors.ConnectionDraftContributors c WHERE c.RevisionId = i.RevisionId AND c.UserId = i.ActivatedBy)
                      OR EXISTS (SELECT 1 FROM connectors.ConnectionSubmissions s
                                 INNER JOIN connectors.DefinitionDraftContributors v ON v.DefinitionVersionId = s.DefinitionVersionId
                                 WHERE s.RevisionId = i.RevisionId AND s.Status = N'Pending' AND v.UserId = i.ActivatedBy)))
        THROW 50495, 'connectors.ConnectionRevisions: a contributor to the revision or to its submitted definition version cannot activate it.', 1;
END;
GO

CREATE OR ALTER TRIGGER connectors.TR_ConnectorDefinitionVersions_Wizard
ON connectors.ConnectorDefinitionVersions
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    -- Cheap exit for the common case: no Draft of an OWNED definition is written (the legacy and test paths insert and update versions of unowned definitions all the time).
    IF EXISTS (SELECT 1 FROM inserted i
               INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = i.DefinitionId
               WHERE i.Status = N'Draft' AND d.OwnerConnectionId IS NOT NULL)
    BEGIN
        -- WA-F01: EVERY insert or update of a Draft version of an OWNED definition records its author against the version, whether or not the connection has a Draft revision.
        INSERT INTO connectors.DefinitionDraftContributors (TenantId, DefinitionId, DefinitionVersionId, UserId)
        SELECT DISTINCT i.TenantId, i.DefinitionId, i.DefinitionVersionId, i.AuthoredBy
        FROM inserted i
        INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = i.DefinitionId AND d.OwnerConnectionId IS NOT NULL
        WHERE i.Status = N'Draft'
          AND NOT EXISTS (SELECT 1 FROM connectors.DefinitionDraftContributors c WHERE c.DefinitionVersionId = i.DefinitionVersionId AND c.UserId = i.AuthoredBy);

        -- It also counts as a contribution to the owner connection's Draft revision when there is one.
        INSERT INTO connectors.ConnectionDraftContributors (TenantId, ConnectionId, RevisionId, UserId)
        SELECT DISTINCT i.TenantId, d.OwnerConnectionId, r.RevisionId, i.AuthoredBy
        FROM inserted i
        INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = i.DefinitionId AND d.OwnerConnectionId IS NOT NULL
        INNER JOIN connectors.ConnectionRevisions r ON r.ConnectionId = d.OwnerConnectionId AND r.Status = N'Draft'
        WHERE i.Status = N'Draft'
          AND NOT EXISTS (SELECT 1 FROM connectors.ConnectionDraftContributors c WHERE c.RevisionId = r.RevisionId AND c.UserId = i.AuthoredBy);
    END

    -- A save of the Draft (Draft stays Draft) supersedes a Pending submission that names this version (updates only; nothing names a version that was just inserted).
    IF EXISTS (SELECT 1 FROM deleted)
        UPDATE s SET Status = N'Superseded', DecidedBy = s.SubmittedBy, DecidedAt = SYSUTCDATETIME()
        FROM connectors.ConnectionSubmissions s
        INNER JOIN inserted i ON i.DefinitionVersionId = s.DefinitionVersionId
        INNER JOIN deleted o ON o.DefinitionVersionId = i.DefinitionVersionId
        WHERE s.Status = N'Pending' AND i.Status = N'Draft' AND o.Status = N'Draft';
END;
GO

-- ===================================================================================================================
-- connectors.SpecImportJobs (import by URL, 5.4)
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.SpecImportJobs', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.SpecImportJobs (
        JobId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_SpecImportJobs PRIMARY KEY CONSTRAINT DF_SpecImportJobs_Id DEFAULT NEWID(),
        TenantId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_SpecImportJobs_Tenant REFERENCES tenancy.Tenants (TenantId),
        ConnectionId UNIQUEIDENTIFIER NULL,
        RequestedBy  UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_SpecImportJobs_RequestedBy REFERENCES tenancy.Users (UserId),
        RequestedAt  DATETIME2        NOT NULL CONSTRAINT DF_SpecImportJobs_RequestedAt DEFAULT SYSUTCDATETIME(),
        Format       NVARCHAR(10)     NOT NULL,
        SourceUrl    NVARCHAR(2048)   NULL,
        Status       NVARCHAR(10)     NOT NULL CONSTRAINT DF_SpecImportJobs_Status DEFAULT N'Pending',
        ClaimedAt    DATETIME2        NULL,
        ClaimedBy    NVARCHAR(100)    NULL,
        CompletedAt  DATETIME2        NULL,
        OutcomeCode  NVARCHAR(40)     NULL,
        ProposalJson NVARCHAR(MAX)    NULL,
        SkippedJson  NVARCHAR(MAX)    NULL,
        CONSTRAINT FK_SpecImportJobs_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT CK_SpecImportJobs_Format CHECK (Format IN (N'openapi', N'postman')),
        CONSTRAINT CK_SpecImportJobs_Status CHECK (Status IN (N'Pending', N'Running', N'Completed', N'Failed', N'Expired')),
        CONSTRAINT CK_SpecImportJobs_Proposal CHECK (ProposalJson IS NULL OR (ISJSON(ProposalJson) = 1 AND DATALENGTH(ProposalJson) <= 4194304)),
        CONSTRAINT CK_SpecImportJobs_Skipped CHECK (SkippedJson IS NULL OR ISJSON(SkippedJson) = 1)
    );
END
GO

-- One open job per requesting user.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_SpecImportJobs_OneOpenPerUser' AND object_id = OBJECT_ID(N'connectors.SpecImportJobs'))
    EXEC (N'CREATE UNIQUE INDEX UX_SpecImportJobs_OneOpenPerUser ON connectors.SpecImportJobs (RequestedBy) WHERE Status IN (N''Pending'', N''Running'')');
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SpecImportJobs_Tenant_RequestedAt' AND object_id = OBJECT_ID(N'connectors.SpecImportJobs'))
    CREATE INDEX IX_SpecImportJobs_Tenant_RequestedAt ON connectors.SpecImportJobs (TenantId, RequestedAt);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SpecImportJobs_User_RequestedAt' AND object_id = OBJECT_ID(N'connectors.SpecImportJobs'))
    CREATE INDEX IX_SpecImportJobs_User_RequestedAt ON connectors.SpecImportJobs (RequestedBy, RequestedAt);
GO

CREATE OR ALTER TRIGGER connectors.TR_SpecImportJobs_IdentityImmutable
ON connectors.SpecImportJobs
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(JobId) OR UPDATE(TenantId) OR UPDATE(ConnectionId) OR UPDATE(RequestedBy) OR UPDATE(RequestedAt) OR UPDATE(Format)
        THROW 50496, 'connectors.SpecImportJobs: the job, tenant, connection, requester, time and format cannot change.', 1;
END;
GO

-- ===================================================================================================================
-- Grants and restrictions
-- ===================================================================================================================
IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
BEGIN
    GRANT SELECT, INSERT ON connectors.ConnectionDraftContributors TO app_role;
    GRANT SELECT, INSERT ON connectors.DefinitionDraftContributors TO app_role;
    GRANT SELECT, INSERT ON connectors.ConnectionSubmissions TO app_role;
    GRANT UPDATE ON connectors.ConnectionSubmissions (Status, DecidedBy, DecidedAt) TO app_role;
    GRANT SELECT, INSERT, DELETE ON connectors.SpecImportJobs TO app_role;
    GRANT UPDATE ON connectors.SpecImportJobs (Status, ClaimedAt, ClaimedBy, CompletedAt, OutcomeCode, ProposalJson, SkippedJson, SourceUrl) TO app_role;
    GRANT UPDATE ON connectors.ConnectorDefinitions (OwnerConnectionId) TO app_role;
END
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON connectors.ConnectionSubmissions TO runner_restrictions;
    DENY INSERT, UPDATE, DELETE ON connectors.ConnectionDraftContributors TO runner_restrictions;
    DENY INSERT, UPDATE, DELETE ON connectors.DefinitionDraftContributors TO runner_restrictions;
    DENY INSERT, DELETE ON connectors.SpecImportJobs TO runner_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.SpecImportJobs (Status, ClaimedAt, ClaimedBy, CompletedAt, OutcomeCode, ProposalJson, SkippedJson, SourceUrl) TO platform_api_restrictions;
END
GO
