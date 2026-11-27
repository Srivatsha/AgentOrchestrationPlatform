-- File: 0072_Connectors_RelationalQueryTests.sql
-- build-project-connections-b B1 (Data Dev), threat-model amendments SE-B08 (schema and grants) and SE-B11 (where the write-right warnings of a query test live).
--
-- WHAT THIS ADDS
--   ref.RelationalJobKindCodes             + row QueryTest: a Runner job that test-runs one approvedQuery SELECT and returns at most a few rows of customer data (D4, SE-B04).
--   connectors.RelationalQueryTestPayloads the 1:1 child of a QueryTest job. The job row stays ids-only (R42); the query text, its declarations and the sample values live here.
--       QueryText, QueryTextSha256, ParametersJson   the forensic record the audit row's queryTextSha256 points to (SE-B08): RETAINED, never purged, immutable.
--       SampleValuesJson                              values the maker typed; live only until the Runner claims the job (it nulls them in the claim transaction); may only go to NULL.
--       ResultJson, ResultPurgeAfter                  the rows and column schema the Runner returns (a RESULT of a Runner job, source of truth: the customer database at that moment),
--                                                     purged after ResultPurgeAfter; nothing else of the payload is ever purged.
--   connectors.RelationalIntrospectionJobs
--       + unique key (TenantId, JobId) so the payload's composite foreign key makes a payload of tenant A for a job of tenant B impossible (SE-B08), not only a JobId match.
--       JobKind joins the identity-immutable trigger (the kind selects the Broker purpose, so changing it would change which login a job may use) and is DENIED to both restricted roles.
--       The kind-fields CHECK learns QueryTest: no proposal, no counts, no truncated flag, no WarningCodes.
--
-- SE-B11 WARNINGS STORAGE DECISION: the write-right warning codes of a query test go in the payload's ResultJson, NOT in the job's WarningCodes. Reason: the kind-fields CHECK stays
-- strict (a QueryTest row carries nothing but status fields), and the warnings are part of the result that is purged with the rows.
--
-- NORMALISATION: the payload is 1:1 with the job and holds only attributes of the test (3NF). TenantId on the payload is a deliberate PROJECTION of the job's TenantId, kept equal by the
-- composite foreign key (TenantId, JobId); source of truth: connectors.RelationalIntrospectionJobs.TenantId. The kind is a foreign key into ref, not a CHECK string.
--
-- CONCURRENCY / LOCK ORDER: the Platform API inserts the job row and then the payload row in ONE transaction (job first, then child, the order everywhere); the Runner updates the job row
-- (claim) and then the payload row (SampleValuesJson, ResultJson) in that same order. The triggers only READ the job row. No transaction here spans a connection to the customer database.
-- INDEXES: the primary key (JobId) serves the Runner's and the GET reader's lookup by job; the composite foreign key (TenantId, JobId) is served by the unique key on the job side and by
-- UX_RelationalQueryTestPayloads_Tenant_Job (needed so the FK check and a tenant-scoped read by (TenantId, JobId) are seeks). The purge scans only rows whose ResultPurgeAfter is set:
-- IX_RelationalQueryTestPayloads_ResultPurge (filtered) serves ExpireStaleAsync without a table scan.
--
-- GRANTS: app_role already holds SELECT, INSERT, UPDATE, DELETE on SCHEMA::connectors and SCHEMA::ref (0011). Deny-only roles (0045, 0052 pattern): the Platform API may insert a payload
-- but never write a result or sample column and never delete one; the Runner may update only SampleValuesJson, ResultJson and ResultPurgeAfter and may never insert or delete a payload.
-- A payload row is deliberately never deleted by any role (the owner of the database aside); a job with a payload cannot be deleted either (plain foreign key).
--
-- THROW numbers 50550-50552. Idempotent: OBJECT_ID / name guards, CREATE OR ALTER TRIGGER, name-guarded seeds; one DDL step per batch.
-- REVERSE: DROP TABLE connectors.RelationalQueryTestPayloads; restore CK_RelationalIntrospectionJobs_KindFields to the two-kind form; drop UQ_RelationalIntrospectionJobs_Tenant_Job;
--          DELETE FROM ref.RelationalJobKindCodes WHERE JobKind = N'QueryTest'; restore TR_RelationalIntrospectionJobs_IdentityImmutable from 0052 (without JobKind).

-- ===================================================================================================================
-- Reference row
-- ===================================================================================================================
INSERT INTO ref.RelationalJobKindCodes (JobKind, Description)
SELECT N'QueryTest', N'A test run of one approvedQuery: a few rows and the column schema, held briefly (the query itself is kept as the forensic record)'
WHERE NOT EXISTS (SELECT 1 FROM ref.RelationalJobKindCodes k WHERE k.JobKind = N'QueryTest');
GO

-- ===================================================================================================================
-- Jobs table: tenant-composite unique key, kind-fields CHECK
-- ===================================================================================================================
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UQ_RelationalIntrospectionJobs_Tenant_Job' AND object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD CONSTRAINT UQ_RelationalIntrospectionJobs_Tenant_Job UNIQUE (TenantId, JobId);
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_KindFields' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs')
           AND definition NOT LIKE N'%QueryTest%')
    ALTER TABLE connectors.RelationalIntrospectionJobs DROP CONSTRAINT CK_RelationalIntrospectionJobs_KindFields;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_KindFields' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD CONSTRAINT CK_RelationalIntrospectionJobs_KindFields CHECK (
        (JobKind = N'Introspection' AND WarningCodes IS NULL)
     OR (JobKind = N'Test' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL)
     OR (JobKind = N'QueryTest' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL AND WarningCodes IS NULL));
GO

-- The job's identity never changes after the insert; JobKind now belongs to it (SE-B08). Same error number as 0052.
CREATE OR ALTER TRIGGER connectors.TR_RelationalIntrospectionJobs_IdentityImmutable
ON connectors.RelationalIntrospectionJobs
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(JobId) OR UPDATE(TenantId) OR UPDATE(ConnectionId) OR UPDATE(RevisionId) OR UPDATE(RequestedBy) OR UPDATE(RequestedAt) OR UPDATE(JobKind)
        THROW 50473, 'connectors.RelationalIntrospectionJobs: the job, tenant, connection, revision, requester and kind cannot change.', 1;
END;
GO

-- ===================================================================================================================
-- connectors.RelationalQueryTestPayloads (D4, SE-B04, SE-B07, SE-B08)
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.RelationalQueryTestPayloads', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.RelationalQueryTestPayloads (
        JobId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_RelationalQueryTestPayloads PRIMARY KEY,
        TenantId         UNIQUEIDENTIFIER NOT NULL,
        QueryText        NVARCHAR(MAX)    NOT NULL, -- 8000 characters at most (D4); NVARCHAR(8000) is not a valid type, so the cap is the CHECK below
        QueryTextSha256  CHAR(64)         NOT NULL, -- lower-case hex of SHA-256(QueryText); the Runner recomputes it (SE-B07)
        ParametersJson   NVARCHAR(MAX)    NOT NULL CONSTRAINT DF_RelationalQueryTestPayloads_Parameters DEFAULT N'[]',
        SampleValuesJson NVARCHAR(4000)   NULL,
        ResultJson       NVARCHAR(MAX)    NULL,
        ResultPurgeAfter DATETIME2        NULL,
        CreatedAt        DATETIME2        NOT NULL CONSTRAINT DF_RelationalQueryTestPayloads_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_RelationalQueryTestPayloads_Job FOREIGN KEY (TenantId, JobId) REFERENCES connectors.RelationalIntrospectionJobs (TenantId, JobId),
        CONSTRAINT CK_RelationalQueryTestPayloads_Query CHECK (LEN(QueryText) BETWEEN 1 AND 8000),
        CONSTRAINT CK_RelationalQueryTestPayloads_Sha CHECK (LEN(QueryTextSha256) = 64 AND QueryTextSha256 COLLATE Latin1_General_BIN NOT LIKE N'%[^0-9a-f]%'),
        CONSTRAINT CK_RelationalQueryTestPayloads_Parameters CHECK (ISJSON(ParametersJson) = 1 AND DATALENGTH(ParametersJson) <= 32768),   -- 16 K characters (UTF-16 bytes)
        CONSTRAINT CK_RelationalQueryTestPayloads_Samples CHECK (SampleValuesJson IS NULL OR ISJSON(SampleValuesJson) = 1),
        CONSTRAINT CK_RelationalQueryTestPayloads_Result CHECK (ResultJson IS NULL OR (ISJSON(ResultJson) = 1 AND DATALENGTH(ResultJson) <= 524288)) -- 256 K characters (UTF-16 bytes)
    );
END
GO

-- The composite FK's own lookup, and the tenant-scoped reader (JobId is already the primary key).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_RelationalQueryTestPayloads_Tenant_Job' AND object_id = OBJECT_ID(N'connectors.RelationalQueryTestPayloads'))
    CREATE UNIQUE INDEX UX_RelationalQueryTestPayloads_Tenant_Job ON connectors.RelationalQueryTestPayloads (TenantId, JobId);
GO

-- The purge (ExpireStaleAsync): payloads whose result is due. Filtered; a clean-up of SampleValuesJson uses the job's status and the primary key.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RelationalQueryTestPayloads_ResultPurge' AND object_id = OBJECT_ID(N'connectors.RelationalQueryTestPayloads'))
    CREATE INDEX IX_RelationalQueryTestPayloads_ResultPurge ON connectors.RelationalQueryTestPayloads (ResultPurgeAfter) WHERE ResultJson IS NOT NULL;
GO

-- Insert and update rules. The job row is only READ here (no lock cycle with the job's own triggers).
--   * a payload belongs to a QueryTest job (50550);
--   * the retained record never changes (50551): JobId, TenantId, QueryText, QueryTextSha256, ParametersJson;
--   * SampleValuesJson may only go to NULL, never NULL -> value (50552), and ResultJson cannot exist while the job is Pending (50552).
CREATE OR ALTER TRIGGER connectors.TR_RelationalQueryTestPayloads_Rules
ON connectors.RelationalQueryTestPayloads
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.RelationalIntrospectionJobs j ON j.JobId = i.JobId
        WHERE j.JobKind <> N'QueryTest')
        THROW 50550, 'connectors.RelationalQueryTestPayloads: a payload can only belong to a QueryTest job.', 1;

    IF EXISTS (SELECT 1 FROM deleted)
    BEGIN
        IF UPDATE(JobId) OR UPDATE(TenantId) OR UPDATE(QueryText) OR UPDATE(QueryTextSha256) OR UPDATE(ParametersJson)
            THROW 50551, 'connectors.RelationalQueryTestPayloads: the job, tenant, query text, its hash and its declarations are the forensic record and cannot change.', 1;

        IF EXISTS (
            SELECT 1
            FROM inserted i
            INNER JOIN deleted d ON d.JobId = i.JobId
            WHERE d.SampleValuesJson IS NULL AND i.SampleValuesJson IS NOT NULL)
            THROW 50552, 'connectors.RelationalQueryTestPayloads: sample values can only be cleared, never set again after the claim.', 1;
    END;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.RelationalIntrospectionJobs j ON j.JobId = i.JobId
        WHERE i.ResultJson IS NOT NULL AND j.Status = N'Pending')
        THROW 50552, 'connectors.RelationalQueryTestPayloads: a result can only be stored after the job was claimed.', 1;
END;
GO

-- ===================================================================================================================
-- Deny-only role restrictions (SE-B08; the roles may not exist in every database)
-- ===================================================================================================================
IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.RelationalIntrospectionJobs (JobKind) TO runner_restrictions;
    DENY INSERT, DELETE ON connectors.RelationalQueryTestPayloads TO runner_restrictions;
    DENY UPDATE ON connectors.RelationalQueryTestPayloads (JobId, TenantId, QueryText, QueryTextSha256, ParametersJson) TO runner_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.RelationalIntrospectionJobs (JobKind) TO platform_api_restrictions;
    DENY DELETE ON connectors.RelationalQueryTestPayloads TO platform_api_restrictions;
    DENY UPDATE ON connectors.RelationalQueryTestPayloads (ResultJson, ResultPurgeAfter, SampleValuesJson) TO platform_api_restrictions;
END
GO
