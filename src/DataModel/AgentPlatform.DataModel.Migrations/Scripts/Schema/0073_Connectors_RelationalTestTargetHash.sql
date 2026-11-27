-- File: 0073_Connectors_RelationalTestTargetHash.sql
-- build-project-connections-b revision cycle 1 (Backend Dev), Security Engineer acceptance finding SE-B11 (blocking): a Connection Test counts as write-rights evidence ONLY for the login and
-- destination it actually tested.
--
-- WHY
--   A Draft revision is edited in place (same RevisionId): the credential pair (connectors.ConnectionRevisions.CredentialTargetType / CredentialScopeName) and the destination
--   (connectors.RelationalConnectionDetails ServerName / Port / DatabaseName) can change after a Test. Without a binding, a clean Test of a read-only pair could be used to approve a query
--   after the Draft was switched to a writable pair. The Runner now records, when it completes a Test job, the SHA-256 of the pair and destination it read and connected to; the approval
--   accepts the Test as evidence only when that hash equals the hash of the revision's CURRENT pair and destination read under the approval lock.
--
-- WHAT THIS ADDS
--   connectors.RelationalIntrospectionJobs.TestedTargetSha256 CHAR(64) NULL   lower-case hex; the hash is computed by ONE pure function (RelationalEngine.Domain WriteRightsTarget.Hash, a
--       versioned, length-prefixed canonical form) on both sides, so the Runner and the Platform API agree. NULL means "no target bound": every job before this migration, every job that is not a
--       finished Test, and a Test whose target could not be read twice identically. NULL is NEVER evidence (this also covers Test rows from before 0072 whose WarningCodes are NULL).
--   CK_RelationalIntrospectionJobs_TestedTargetSha256   64 lower-hex characters when present (binary collation, as the payload hash check in 0072).
--   CK_RelationalIntrospectionJobs_KindFields           Introspection and QueryTest rows carry NULL TestedTargetSha256; only a Test row may hold a value.
--   TR_RelationalIntrospectionJobs_TestedTarget         the value may only go NULL -> value (never changed, never cleared, never set at INSERT): THROW 50553.
--   platform_api_restrictions                           DENY UPDATE on (TestedTargetSha256): the Platform API only READS it (a column-scoped INSERT deny is not possible in SQL Server, so the trigger refuses any value at insert for every principal). The Runner may set it (its existing UPDATE grant) and already cannot insert jobs (0052).
--
-- NORMALISATION: the hash is a derived attribute of the test (what it tested); source of truth for the pair and destination: ConnectionRevisions and RelationalConnectionDetails at the moment the Runner
-- read them. The job row keeps only the digest, never the names (no scope name, host or database appears in this column).
-- CONCURRENCY / LOCK ORDER: no new lock; the trigger only reads inserted and deleted. The Runner's completion is the same single UPDATE of the job row as before.
-- INDEXES: none; the column is only read with the job row already found by (TenantId, ConnectionId, RevisionId, JobKind) in the approval.
-- THROW number 50553. Idempotent: column / constraint name guards, CREATE OR ALTER TRIGGER; one DDL step per batch.
-- REVERSE: DROP TRIGGER connectors.TR_RelationalIntrospectionJobs_TestedTarget; restore CK_RelationalIntrospectionJobs_KindFields to its 0072 form; drop CK_RelationalIntrospectionJobs_TestedTargetSha256;
--          ALTER TABLE connectors.RelationalIntrospectionJobs DROP COLUMN TestedTargetSha256.

IF COL_LENGTH(N'connectors.RelationalIntrospectionJobs', N'TestedTargetSha256') IS NULL
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD TestedTargetSha256 CHAR(64) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_TestedTargetSha256' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD CONSTRAINT CK_RelationalIntrospectionJobs_TestedTargetSha256 CHECK (
        TestedTargetSha256 IS NULL OR (LEN(TestedTargetSha256) = 64 AND TestedTargetSha256 COLLATE Latin1_General_BIN NOT LIKE N'%[^0-9a-f]%'));
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_KindFields' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs')
           AND definition NOT LIKE N'%TestedTargetSha256%')
    ALTER TABLE connectors.RelationalIntrospectionJobs DROP CONSTRAINT CK_RelationalIntrospectionJobs_KindFields;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_KindFields' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD CONSTRAINT CK_RelationalIntrospectionJobs_KindFields CHECK (
        (JobKind = N'Introspection' AND WarningCodes IS NULL AND TestedTargetSha256 IS NULL)
     OR (JobKind = N'Test' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL)
     OR (JobKind = N'QueryTest' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL AND WarningCodes IS NULL AND TestedTargetSha256 IS NULL));
GO

-- The binding is written once, by the Runner, at completion: NULL -> value only. No INSERT may carry a value.
CREATE OR ALTER TRIGGER connectors.TR_RelationalIntrospectionJobs_TestedTarget
ON connectors.RelationalIntrospectionJobs
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF NOT EXISTS (SELECT 1 FROM deleted)
    BEGIN
        IF EXISTS (SELECT 1 FROM inserted WHERE TestedTargetSha256 IS NOT NULL)
            THROW 50553, 'connectors.RelationalIntrospectionJobs: the tested target hash is set by the Runner at completion, never at insert.', 1;
    END
    ELSE IF UPDATE(TestedTargetSha256)
    BEGIN
        IF EXISTS (
            SELECT 1
            FROM inserted i
            INNER JOIN deleted d ON d.JobId = i.JobId
            WHERE d.TestedTargetSha256 IS NOT NULL
               OR (d.TestedTargetSha256 IS NULL AND i.TestedTargetSha256 IS NOT NULL AND i.JobKind <> N'Test'))
            THROW 50553, 'connectors.RelationalIntrospectionJobs: the tested target hash can only be set once, on a Test job.', 1;
    END;
END;
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.RelationalIntrospectionJobs (TestedTargetSha256) TO platform_api_restrictions;
END
GO
