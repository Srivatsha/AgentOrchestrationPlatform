-- File: 0055_Connectors_RelationalWizardWiring.sql
-- build-connection-wizard part B (deliverable 8, threat model docs/architecture/threat-models/connection-wizard.md sections 5.6.2 and 5.6.8; controls W31, W37, W40).
-- PROVISIONAL NUMBER: the file name is the only thing that carries the number, so taking the next free number at merge time is a rename (the script is idempotent).
--
-- WHAT THIS CHANGES
--   ref.RelationalJobKindCodes                       the kind of a Relational job as data (Test, Introspection), not a CHECK-constrained magic string.
--   ref.RelationalCostGuardModeCodes                 the per-connection cost guard mode as data (Default, Custom, Off).
--   connectors.RelationalIntrospectionJobs           + JobKind (FK, default Introspection), WarningCodes (the write-right warnings of a Test), ElapsedMs. A relational TEST result does not fit
--                                                    connectors.ConnectionTests (its code CHECK is the HTTP one), so the one job table now carries both kinds. One open job of ANY kind per
--                                                    connection (the existing filtered unique index). A Test job never carries a proposal.
--   security.CredentialLeases                        + RelationalJobId. The owner CHECK becomes "exactly one of RunId, ConnectionTestId, RelationalJobId"; a filtered UNIQUE index allows one
--                                                    unrevoked lease per relational job (race safe at the database); app_role may not UPDATE the column (0051 pattern). No foreign key (same
--                                                    reason as ConnectionTestId: the Runner sweep deletes finished jobs, this table is append-only).
--   connectors.RelationalConnectionDetails           + CostGuardMode (FK, default Default) and CostGuardLimit. Revision content: frozen with the revision by the existing trigger, so
--                                                    changing the cost guard (including Off) needs a new revision activated by a second person (R29, C18).
--
-- NORMALISATION: CostGuardMode/CostGuardLimit are attributes of the details row (1:1 with the revision) so they live on it (3NF); JobKind, WarningCodes and ElapsedMs are attributes of the job.
-- WarningCodes is a short comma list of fixed engine codes (never text); it is a RESULT of a Runner job, stored so the Platform API can read it without connecting.
-- LOCK ORDER: unchanged (Connections row, revision row, details row). INDEXES: the probe-count index gains RelationalJobId as an INCLUDE column (the per-tenant, per-hour probe count now counts both
-- owners); the one-open-job and the (TenantId, RequestedAt) job indexes already serve the claim and the rolling-minute limit.
--
-- IDEMPOTENT: every statement is guarded; one DDL step per batch.
-- REVERSE: ALTER TABLE connectors.RelationalConnectionDetails DROP COLUMN CostGuardLimit, CostGuardMode (drop the checks and the default first);
--          ALTER TABLE connectors.RelationalIntrospectionJobs DROP COLUMN ElapsedMs, WarningCodes, JobKind; DROP TABLE ref.RelationalCostGuardModeCodes, ref.RelationalJobKindCodes;
--          DROP INDEX UX_CredentialLeases_OpenRelationalJob ON security.CredentialLeases; restore CK_CredentialLeases_Owner to the two-column form; DROP COLUMN RelationalJobId.

-- ===================================================================================================================
-- Reference tables
-- ===================================================================================================================
IF OBJECT_ID(N'ref.RelationalJobKindCodes', N'U') IS NULL
BEGIN
    CREATE TABLE ref.RelationalJobKindCodes (
        JobKind     NVARCHAR(20)  NOT NULL CONSTRAINT PK_RelationalJobKindCodes PRIMARY KEY,
        Description NVARCHAR(200) NOT NULL
    );
END
GO

INSERT INTO ref.RelationalJobKindCodes (JobKind, Description)
SELECT v.JobKind, v.Description
FROM (VALUES
    (N'Test',          N'A connection test from the execution zone: a result code, warning codes and the elapsed time, no proposal'),
    (N'Introspection', N'A metadata-only introspection that proposes read operations')) AS v (JobKind, Description)
WHERE NOT EXISTS (SELECT 1 FROM ref.RelationalJobKindCodes k WHERE k.JobKind = v.JobKind);
GO

IF OBJECT_ID(N'ref.RelationalCostGuardModeCodes', N'U') IS NULL
BEGIN
    CREATE TABLE ref.RelationalCostGuardModeCodes (
        CostGuardMode NVARCHAR(10)  NOT NULL CONSTRAINT PK_RelationalCostGuardModeCodes PRIMARY KEY,
        Description   NVARCHAR(200) NOT NULL
    );
END
GO

INSERT INTO ref.RelationalCostGuardModeCodes (CostGuardMode, Description)
SELECT v.CostGuardMode, v.Description
FROM (VALUES
    (N'Default', N'The operator default estimated-cost limit (RelationalEngine:QueryCostLimit, 100)'),
    (N'Custom',  N'A per-connection limit from 1 to 10,000, approved with the revision'),
    (N'Off',     N'No cost limit (SET QUERY_GOVERNOR_COST_LIMIT 0); approved with the revision')) AS v (CostGuardMode, Description)
WHERE NOT EXISTS (SELECT 1 FROM ref.RelationalCostGuardModeCodes m WHERE m.CostGuardMode = v.CostGuardMode);
GO

-- ===================================================================================================================
-- connectors.RelationalIntrospectionJobs: job kind, warnings, elapsed time
-- ===================================================================================================================
IF COL_LENGTH(N'connectors.RelationalIntrospectionJobs', N'JobKind') IS NULL
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD JobKind NVARCHAR(20) NOT NULL
        CONSTRAINT DF_RelationalIntrospectionJobs_Kind DEFAULT N'Introspection'
        CONSTRAINT FK_RelationalIntrospectionJobs_Kind REFERENCES ref.RelationalJobKindCodes (JobKind);
GO

IF COL_LENGTH(N'connectors.RelationalIntrospectionJobs', N'WarningCodes') IS NULL
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD WarningCodes NVARCHAR(200) NULL;
GO

IF COL_LENGTH(N'connectors.RelationalIntrospectionJobs', N'ElapsedMs') IS NULL
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD ElapsedMs INT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_KindFields' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD CONSTRAINT CK_RelationalIntrospectionJobs_KindFields CHECK (
        (JobKind = N'Introspection' AND WarningCodes IS NULL)
     OR (JobKind = N'Test' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL));
GO

-- The deny-only role restrictions of 0052 name the result columns; the Platform API may not write the new ones either.
IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.RelationalIntrospectionJobs (WarningCodes, ElapsedMs) TO platform_api_restrictions;
END
GO

-- ===================================================================================================================
-- connectors.RelationalConnectionDetails: the cost guard (revision content)
-- ===================================================================================================================
IF COL_LENGTH(N'connectors.RelationalConnectionDetails', N'CostGuardMode') IS NULL
    ALTER TABLE connectors.RelationalConnectionDetails ADD CostGuardMode NVARCHAR(10) NOT NULL
        CONSTRAINT DF_RelationalConnectionDetails_CostGuardMode DEFAULT N'Default'
        CONSTRAINT FK_RelationalConnectionDetails_CostGuardMode REFERENCES ref.RelationalCostGuardModeCodes (CostGuardMode);
GO

IF COL_LENGTH(N'connectors.RelationalConnectionDetails', N'CostGuardLimit') IS NULL
    ALTER TABLE connectors.RelationalConnectionDetails ADD CostGuardLimit INT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalConnectionDetails_CostGuard' AND parent_object_id = OBJECT_ID(N'connectors.RelationalConnectionDetails'))
    ALTER TABLE connectors.RelationalConnectionDetails ADD CONSTRAINT CK_RelationalConnectionDetails_CostGuard CHECK (
        (CostGuardMode = N'Custom' AND CostGuardLimit BETWEEN 1 AND 10000)
     OR (CostGuardMode <> N'Custom' AND CostGuardLimit IS NULL));
GO

-- ===================================================================================================================
-- security.CredentialLeases: the run-less lease of a relational job (W31)
-- ===================================================================================================================
IF COL_LENGTH(N'security.CredentialLeases', N'RelationalJobId') IS NULL
    ALTER TABLE security.CredentialLeases ADD RelationalJobId UNIQUEIDENTIFIER NULL;
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_CredentialLeases_Owner' AND parent_object_id = OBJECT_ID(N'security.CredentialLeases')
           AND definition NOT LIKE N'%RelationalJobId%')
    ALTER TABLE security.CredentialLeases DROP CONSTRAINT CK_CredentialLeases_Owner;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_CredentialLeases_Owner' AND parent_object_id = OBJECT_ID(N'security.CredentialLeases'))
    ALTER TABLE security.CredentialLeases ADD CONSTRAINT CK_CredentialLeases_Owner CHECK (
        (CASE WHEN RunId IS NOT NULL THEN 1 ELSE 0 END) + (CASE WHEN ConnectionTestId IS NOT NULL THEN 1 ELSE 0 END) + (CASE WHEN RelationalJobId IS NOT NULL THEN 1 ELSE 0 END) = 1);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_CredentialLeases_OpenRelationalJob' AND object_id = OBJECT_ID(N'security.CredentialLeases'))
    -- At most one unrevoked lease per relational job. (A filtered index: clients must run with QUOTED_IDENTIFIER ON, which SqlClient and EF Core do by default.)
    CREATE UNIQUE INDEX UX_CredentialLeases_OpenRelationalJob ON security.CredentialLeases (RelationalJobId) WHERE RelationalJobId IS NOT NULL AND RevokedAt IS NULL;
GO

-- The per-tenant, per-hour probe count now counts both owners: rebuild the index with both ids included.
IF EXISTS (SELECT 1 FROM sys.indexes i WHERE i.name = N'IX_CredentialLeases_Probe' AND i.object_id = OBJECT_ID(N'security.CredentialLeases')
           AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                           WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 1 AND c.name = N'RelationalJobId'))
    DROP INDEX IX_CredentialLeases_Probe ON security.CredentialLeases;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_CredentialLeases_Probe' AND object_id = OBJECT_ID(N'security.CredentialLeases'))
    CREATE INDEX IX_CredentialLeases_Probe ON security.CredentialLeases (TenantId, IssuedAt) INCLUDE (ConnectionTestId, RelationalJobId);
GO

IF DATABASE_PRINCIPAL_ID('app_role') IS NOT NULL
BEGIN
    DENY UPDATE ON security.CredentialLeases (RelationalJobId) TO app_role;
END
GO

-- ===================================================================================================================
-- WB-F01(c) backstop: a Draft's details cannot change while a relational job (Test or Introspection) is open on that revision
-- ===================================================================================================================
-- The application refuses the save first (409 JOB_OPEN, under the connection lock the job insert also takes). This trigger is the database-side backstop for any other writer: it closes the
-- window in which the Runner reads a Draft's server twice (its own host decision, then the dial) while an author swaps the server. It fires only when a content column really changes, so a
-- save of identical details (for example a wizard save of an unchanged form) is allowed. It reads the filtered one-open-job index; it takes no lock the Runner's job completion needs.
CREATE OR ALTER TRIGGER connectors.TR_RelationalConnectionDetails_NoChangeWhileJobOpen
ON connectors.RelationalConnectionDetails
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.TenantId = i.TenantId AND d.ConnectionId = i.ConnectionId AND d.RevisionId = i.RevisionId
        WHERE (i.ServerName <> d.ServerName OR i.Port <> d.Port OR i.DatabaseName <> d.DatabaseName OR i.EncryptMode <> d.EncryptMode OR i.TrustServerCertificate <> d.TrustServerCertificate
               OR i.ReadIntent <> d.ReadIntent OR i.CostGuardMode <> d.CostGuardMode OR ISNULL(i.CostGuardLimit, -1) <> ISNULL(d.CostGuardLimit, -1))
          AND EXISTS (
              SELECT 1 FROM connectors.RelationalIntrospectionJobs j
              WHERE j.ConnectionId = i.ConnectionId AND j.RevisionId = i.RevisionId AND j.Status IN (N'Pending', N'Running')))
        THROW 50474, 'connectors.RelationalConnectionDetails: the details of a revision cannot change while a relational Test or Discover job is open on it.', 1;
END;
GO

-- ===================================================================================================================
-- The demo-lab credential scope of the Relational target type (operator data; a tenant picks it by name in the wizard)
-- ===================================================================================================================
INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName)
SELECT N'Relational', N'db-read'
WHERE NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = N'Relational' AND ScopeName = N'db-read');
GO
