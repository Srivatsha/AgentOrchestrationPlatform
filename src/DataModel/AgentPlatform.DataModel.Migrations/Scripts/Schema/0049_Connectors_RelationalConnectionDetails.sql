-- File: 0049_Connectors_RelationalConnectionDetails.sql
-- build-data-engine-relational (Data Dev). PROVISIONAL NUMBER: the file name is the only thing that carries the number, so taking the next free number at
-- merge time is a rename (the script is idempotent, so a database that already ran it under another name is unaffected).
--
-- WHAT THIS ADDS (threat model R27-R29, R32, R42, E1, E5; owner scope: "connection details in a NEW table keyed by tenant + connection"):
--   ref.RelationalEncryptModeCodes       the three encrypt modes as data (Optional, Mandatory, Strict), not a CHECK-constrained magic string.
--   ref.RelationalJobStatusCodes         the status values of a Relational job (Pending, Running, Completed, Failed, Expired).
--   connectors.RelationalConnectionDetails
--       The typed target of ONE connection REVISION: server, port, database, encrypt mode, trust-server-certificate flag, read intent. Keyed
--       (TenantId, ConnectionId, RevisionId) and FROZEN with the revision (E1: details keyed only by connection would let one Admin re-point every pinned
--       tool, the confused deputy C18 closed for base URLs). There is NO secret column of any kind (no user, password, key or connection string, R28);
--       the login comes from IDatabaseLoginSource.
--   connectors.RelationalIntrospectionJobs
--       One row per introspection job (R42: ids only from the Platform API) and the PLACE for its result (E5): the Runner writes a metadata-only proposal
--       (a Relational manifest text) and counts; the Platform API turns it into a Draft definition version AS THE REQUESTING USER (C40 forbids the Runner
--       to write definition versions). One open job per connection (filtered unique index), like connectors.ConnectionTests.
--
-- NORMALISATION: details are 1:1 with a revision and hold only attributes of that revision (3NF); the (TenantId, ConnectionId) columns are a deliberate
-- PROJECTION of the revision's own keys, kept equal by TWO foreign keys: (TenantId, ConnectionId) -> connectors.Connections (the tenant-composite key
-- that already exists) and (ConnectionId, RevisionId) -> connectors.ConnectionRevisions (the existing unique key). Together they make the triple
-- consistent without altering either framework table. Source of truth for the tenant: connectors.Connections.TenantId.
-- ProposalJson on the job is a RESULT of a Runner job (the source of truth is the live customer database at that moment), stored so the Platform API can
-- read it without connecting (R40); it holds metadata only (R43).
--
-- CONCURRENCY / LOCK ORDER: a details row is written while its revision is a Draft. The insert trigger reads the revision row WITH (HOLDLOCK), so an
-- activation (which updates that revision row) either waits for the insert transaction to finish or is seen by the trigger (which then refuses): details
-- can never be added to a revision that has just become Active. Order everywhere: Connections row, then the revision row, then the details row (the
-- same order SqlConnectionStore documents); the triggers only READ the revision row, so no new lock cycle is introduced.
-- INDEXES: the primary key serves the only reader (FindAsync by tenant, connection and revision). The job table has the one-open-job filtered unique
-- index (also what the Runner's claim looks up) and (TenantId, RequestedAt) for the rolling-minute limit and retention, the same access paths as ConnectionTests.
--
-- GRANTS: app_role already holds SELECT, INSERT, UPDATE, DELETE on SCHEMA::connectors and SCHEMA::ref (0011). The deny-only roles (0045): the Runner may
-- read details but never write them nor create or delete jobs (it only updates a job it claimed); the Platform API may not write a job's result columns.
--
-- THROW numbers 50470-50473 are used here. Idempotent: OBJECT_ID guards, CREATE OR ALTER TRIGGER, name-guarded seeds. A fresh database and an existing
-- one reach the same state.
--
-- REVERSE: DROP TABLE connectors.RelationalIntrospectionJobs; DROP TABLE connectors.RelationalConnectionDetails;
--          DROP TABLE ref.RelationalJobStatusCodes; DROP TABLE ref.RelationalEncryptModeCodes;

-- ===================================================================================================================
-- Reference tables
-- ===================================================================================================================

IF OBJECT_ID(N'ref.RelationalEncryptModeCodes', N'U') IS NULL
BEGIN
    CREATE TABLE ref.RelationalEncryptModeCodes (
        EncryptModeCode NVARCHAR(20)  NOT NULL CONSTRAINT PK_RelationalEncryptModeCodes PRIMARY KEY,
        Description     NVARCHAR(200) NOT NULL
    );
END
GO

INSERT INTO ref.RelationalEncryptModeCodes (EncryptModeCode, Description)
SELECT v.EncryptModeCode, v.Description
FROM (VALUES
    (N'Optional',  N'No encryption required; refused outside Development (R34)'),
    (N'Mandatory', N'TLS required (TDS 7.x with encryption)'),
    (N'Strict',    N'TLS first (TDS 8, strict)')) AS v (EncryptModeCode, Description)
WHERE NOT EXISTS (SELECT 1 FROM ref.RelationalEncryptModeCodes e WHERE e.EncryptModeCode = v.EncryptModeCode);
GO

IF OBJECT_ID(N'ref.RelationalJobStatusCodes', N'U') IS NULL
BEGIN
    CREATE TABLE ref.RelationalJobStatusCodes (
        StatusCode  NVARCHAR(20)  NOT NULL CONSTRAINT PK_RelationalJobStatusCodes PRIMARY KEY,
        Description NVARCHAR(200) NOT NULL,
        IsOpen      BIT           NOT NULL
    );
END
GO

INSERT INTO ref.RelationalJobStatusCodes (StatusCode, Description, IsOpen)
SELECT v.StatusCode, v.Description, v.IsOpen
FROM (VALUES
    (N'Pending',   N'Inserted by the Platform API, not yet claimed by a Runner', CAST(1 AS BIT)),
    (N'Running',   N'Claimed by a Runner',                                       CAST(1 AS BIT)),
    (N'Completed', N'The Runner finished and wrote its result',                  CAST(0 AS BIT)),
    (N'Failed',    N'The Runner finished with a failure code',                   CAST(0 AS BIT)),
    (N'Expired',   N'A claim was not completed in time',                         CAST(0 AS BIT))) AS v (StatusCode, Description, IsOpen)
WHERE NOT EXISTS (SELECT 1 FROM ref.RelationalJobStatusCodes s WHERE s.StatusCode = v.StatusCode);
GO

-- ===================================================================================================================
-- connectors.RelationalConnectionDetails (R28, R29, E1)
-- ===================================================================================================================

IF OBJECT_ID(N'connectors.RelationalConnectionDetails', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.RelationalConnectionDetails (
        TenantId               UNIQUEIDENTIFIER NOT NULL,
        ConnectionId           UNIQUEIDENTIFIER NOT NULL,
        RevisionId             UNIQUEIDENTIFIER NOT NULL,
        ServerName             NVARCHAR(255)    NOT NULL, -- shape and allow-list rules live in code (DatabaseTargetPolicy); this table holds only what a writer cannot be trusted with
        Port                   INT              NOT NULL,
        DatabaseName           NVARCHAR(128)    NOT NULL,
        EncryptMode            NVARCHAR(20)     NOT NULL CONSTRAINT DF_RelationalConnectionDetails_Encrypt DEFAULT N'Mandatory'
                                                CONSTRAINT FK_RelationalConnectionDetails_Encrypt REFERENCES ref.RelationalEncryptModeCodes (EncryptModeCode),
        TrustServerCertificate BIT              NOT NULL CONSTRAINT DF_RelationalConnectionDetails_Trust DEFAULT 0,
        ReadIntent             BIT              NOT NULL CONSTRAINT DF_RelationalConnectionDetails_ReadIntent DEFAULT 1,
        CreatedAt              DATETIME2        NOT NULL CONSTRAINT DF_RelationalConnectionDetails_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_RelationalConnectionDetails PRIMARY KEY (TenantId, ConnectionId, RevisionId),
        CONSTRAINT FK_RelationalConnectionDetails_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT FK_RelationalConnectionDetails_Revision FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId),
        CONSTRAINT CK_RelationalConnectionDetails_Server CHECK (LEN(ServerName) BETWEEN 1 AND 255),
        CONSTRAINT CK_RelationalConnectionDetails_Port CHECK (Port BETWEEN 1 AND 65535),
        CONSTRAINT CK_RelationalConnectionDetails_Database CHECK (LEN(DatabaseName) BETWEEN 1 AND 128)
    );
END
GO

-- A revision has at most one details row (the primary key), and the revision-side lookup is covered by the FK's own index need: (ConnectionId, RevisionId).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RelationalConnectionDetails_Revision' AND object_id = OBJECT_ID(N'connectors.RelationalConnectionDetails'))
    CREATE INDEX IX_RelationalConnectionDetails_Revision ON connectors.RelationalConnectionDetails (ConnectionId, RevisionId);
GO

-- Details are written only while the revision is a Draft and freeze with it (R29). The revision row is read WITH (HOLDLOCK) so a concurrent activation cannot slip between check and write.
CREATE OR ALTER TRIGGER connectors.TR_RelationalConnectionDetails_DraftOnly
ON connectors.RelationalConnectionDetails
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted)
       AND (UPDATE(TenantId) OR UPDATE(ConnectionId) OR UPDATE(RevisionId))
        THROW 50470, 'connectors.RelationalConnectionDetails: the tenant, connection and revision of a details row cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.ConnectionRevisions r WITH (HOLDLOCK) ON r.RevisionId = i.RevisionId
        WHERE r.Status <> N'Draft')
        THROW 50471, 'connectors.RelationalConnectionDetails: details can only be written while the revision is a Draft; an Active, Superseded or Discarded revision is immutable.', 1;
END;
GO

CREATE OR ALTER TRIGGER connectors.TR_RelationalConnectionDetails_NotDeletable
ON connectors.RelationalConnectionDetails
AFTER DELETE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN connectors.ConnectionRevisions r WITH (HOLDLOCK) ON r.RevisionId = d.RevisionId
        WHERE r.Status <> N'Draft')
        THROW 50472, 'connectors.RelationalConnectionDetails: the details of an Active, Superseded or Discarded revision cannot be deleted.', 1;
END;
GO

-- ===================================================================================================================
-- connectors.RelationalIntrospectionJobs (R42, R43, R44, E5)
-- ===================================================================================================================

IF OBJECT_ID(N'connectors.RelationalIntrospectionJobs', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.RelationalIntrospectionJobs (
        JobId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_RelationalIntrospectionJobs PRIMARY KEY CONSTRAINT DF_RelationalIntrospectionJobs_Id DEFAULT NEWID(),
        TenantId     UNIQUEIDENTIFIER NOT NULL,
        ConnectionId UNIQUEIDENTIFIER NOT NULL,
        RevisionId   UNIQUEIDENTIFIER NOT NULL, -- a Draft or Active revision, so a checker can introspect before activating
        RequestedBy  UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_RelationalIntrospectionJobs_RequestedBy REFERENCES tenancy.Users (UserId),
        RequestedAt  DATETIME2        NOT NULL CONSTRAINT DF_RelationalIntrospectionJobs_RequestedAt DEFAULT SYSUTCDATETIME(),
        Status       NVARCHAR(20)     NOT NULL CONSTRAINT DF_RelationalIntrospectionJobs_Status DEFAULT N'Pending'
                                      CONSTRAINT FK_RelationalIntrospectionJobs_Status REFERENCES ref.RelationalJobStatusCodes (StatusCode),
        ClaimedAt    DATETIME2        NULL,
        ClaimedBy    NVARCHAR(100)    NULL, -- Runner instance identifier
        CompletedAt  DATETIME2        NULL,
        OutcomeCode  NVARCHAR(40)     NULL, -- OK or a stable engine code; never an error text
        ObjectCount  INT              NULL,
        ColumnCount  INT              NULL,
        Truncated    BIT              NULL,
        ProposalJson NVARCHAR(MAX)    NULL, -- the metadata-only manifest text of the proposal (R43); the Platform API makes the Draft from it as the requester (R44)
        CONSTRAINT FK_RelationalIntrospectionJobs_Connection FOREIGN KEY (TenantId, ConnectionId) REFERENCES connectors.Connections (TenantId, ConnectionId),
        CONSTRAINT FK_RelationalIntrospectionJobs_Revision FOREIGN KEY (ConnectionId, RevisionId) REFERENCES connectors.ConnectionRevisions (ConnectionId, RevisionId),
        CONSTRAINT CK_RelationalIntrospectionJobs_Counts CHECK ((ObjectCount IS NULL OR ObjectCount >= 0) AND (ColumnCount IS NULL OR ColumnCount >= 0)),
        CONSTRAINT CK_RelationalIntrospectionJobs_Proposal CHECK (ProposalJson IS NULL OR (ISJSON(ProposalJson) = 1 AND DATALENGTH(ProposalJson) <= 4194304)),
        CONSTRAINT CK_RelationalIntrospectionJobs_StatusFields CHECK (
            (Status = N'Pending'   AND ClaimedAt IS NULL     AND CompletedAt IS NULL     AND OutcomeCode IS NULL AND ProposalJson IS NULL)
         OR (Status = N'Running'   AND ClaimedAt IS NOT NULL AND CompletedAt IS NULL     AND OutcomeCode IS NULL AND ProposalJson IS NULL)
         OR (Status = N'Completed' AND ClaimedAt IS NOT NULL AND CompletedAt IS NOT NULL AND OutcomeCode IS NOT NULL)
         OR (Status = N'Failed'    AND ClaimedAt IS NOT NULL AND CompletedAt IS NOT NULL AND OutcomeCode IS NOT NULL AND ProposalJson IS NULL)
         OR (Status = N'Expired'   AND CompletedAt IS NOT NULL AND OutcomeCode IS NULL AND ProposalJson IS NULL))
    );
END
GO

-- One open (Pending or Running) job per connection (R42); also the Runner's claim lookup.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_RelationalIntrospectionJobs_OneOpen' AND object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    CREATE UNIQUE INDEX UX_RelationalIntrospectionJobs_OneOpen ON connectors.RelationalIntrospectionJobs (ConnectionId) WHERE Status IN (N'Pending', N'Running');
GO

-- Per-tenant rolling-minute request count and the retention delete (the same access paths as ConnectionTests).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RelationalIntrospectionJobs_Tenant_RequestedAt' AND object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    CREATE INDEX IX_RelationalIntrospectionJobs_Tenant_RequestedAt ON connectors.RelationalIntrospectionJobs (TenantId, RequestedAt);
GO

-- The job's identity never changes after the insert.
CREATE OR ALTER TRIGGER connectors.TR_RelationalIntrospectionJobs_IdentityImmutable
ON connectors.RelationalIntrospectionJobs
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(JobId) OR UPDATE(TenantId) OR UPDATE(ConnectionId) OR UPDATE(RevisionId) OR UPDATE(RequestedBy) OR UPDATE(RequestedAt)
        THROW 50473, 'connectors.RelationalIntrospectionJobs: the job, tenant, connection, revision and requester cannot change.', 1;
END;
GO

-- ===================================================================================================================
-- Deny-only role restrictions (C40, same pattern as 0045; the roles may not exist in every database)
-- ===================================================================================================================

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON connectors.RelationalConnectionDetails TO runner_restrictions;
    DENY INSERT, DELETE ON connectors.RelationalIntrospectionJobs TO runner_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.RelationalIntrospectionJobs (Status, ClaimedAt, ClaimedBy, CompletedAt, OutcomeCode, ObjectCount, ColumnCount, Truncated, ProposalJson) TO platform_api_restrictions;
END
GO
