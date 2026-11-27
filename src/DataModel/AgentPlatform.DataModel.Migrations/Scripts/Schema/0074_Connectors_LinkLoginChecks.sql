-- File: 0074_Connectors_LinkLoginChecks.sql
-- build-project-connections-b, owner-requested extra revision (2026-11-27): a project link's login must meet the SAME read-only rule as the connection's own login (SE-B11).
--
-- WHY
--   A project link carries its own login pair (connectors.ProjectConnectionLinkRevisions.CredentialTargetType / CredentialScopeName, FROZEN per revision, immutable, migration 0069). The
--   connection's own Test job proves the connection's pair is read-only; it says nothing about a link's pair. A new job kind, LinkLoginCheck, lets the Runner connect to the connection's
--   approved (Active) destination with the LINK REVISION's frozen pair and read write rights only (no data). Approving the link revision then needs evidence bound to
--   (link pair + the connection's Active destination) with the same TestedTargetSha256 digest as 0073 (computed by the one pure function on both sides).
--
-- WHAT THIS ADDS
--   ref.RelationalJobKindCodes                       + row LinkLoginCheck.
--   connectors.RelationalIntrospectionJobs.LinkRevisionId  UNIQUEIDENTIFIER NULL   the link revision whose frozen login the job checks. NOT NULL exactly when JobKind = LinkLoginCheck.
--       FK_RelationalIntrospectionJobs_LinkRevision      (TenantId, LinkRevisionId) -> connectors.ProjectConnectionLinkRevisions (TenantId, RevisionId): the tenant must match (the
--                                                        unique key UQ_ProjectConnectionLinkRevisions_Tenant_Id already exists from 0069). MATCH SIMPLE: NULL (every other kind) skips it.
--       CK_RelationalIntrospectionJobs_KindFields        rewritten: LinkLoginCheck carries no proposal, counts or Truncated; WarningCodes and TestedTargetSha256 ARE allowed (the write-right
--                                                        codes, like a Test job); LinkRevisionId is NOT NULL for it and NULL for every other kind; Introspection/Test/QueryTest rules are as in 0072/0073.
--       TR_RelationalIntrospectionJobs_LinkLoginCheck    AFTER INSERT: the link revision's link belongs to the job's ConnectionId (THROW 50554) and the revision has a credential pair, i.e.
--                                                        CredentialScopeName IS NOT NULL (THROW 50555). Only READS the link tables (no lock cycle).
--       TR_RelationalIntrospectionJobs_TestedTarget      (0073) extended: the hash may be set NULL -> value once on a Test OR LinkLoginCheck job (50553 otherwise); never at insert.
--       TR_RelationalIntrospectionJobs_IdentityImmutable (0052/0072) extended: LinkRevisionId cannot change (50473).
--       IX_RelationalIntrospectionJobs_LinkRevision      filtered (LinkRevisionId IS NOT NULL) on (TenantId, LinkRevisionId) INCLUDE (Status, OutcomeCode, CompletedAt, TestedTargetSha256, WarningCodes):
--                                                        the approval's evidence lookup ("latest finished check of this link revision") is one seek, and it is the FK's own supporting index.
--   runner_restrictions, platform_api_restrictions   DENY UPDATE on (LinkRevisionId). (The Runner already cannot insert or delete jobs, 0052; the Platform API inserts the job.)
--
-- UNCHANGED, DELIBERATELY: UX_RelationalIntrospectionJobs_OneOpen (one Pending/Running job per connection) applies to LinkLoginCheck jobs too; the Runner's claim lookup is unchanged.
-- The job's RevisionId stays the connection's revision (the Active one the check connects to); the destination is read from it, the login from the link revision.
--
-- NORMALISATION: LinkRevisionId is an attribute of the job (which login it checked); it is a foreign key, not a copy of the pair (the pair's source of truth stays the link revision). The hash
-- is a derived result of the check, a projection with source of truth: the link revision's pair and the connection revision's destination at the moment the Runner read them (as 0073).
-- CONCURRENCY / LOCK ORDER: the Platform API inserts the job row (the triggers read link revision then link). The Runner updates only the job row. No new lock order: job row first, and the
-- link tables are only read. No transaction here spans a connection to the customer database.
-- THROW numbers 50554-50555 (50553 and 50473 are reused from 0073 and 0052). Idempotent: column / constraint / index name guards, CREATE OR ALTER TRIGGER; one DDL step per batch.
-- REVERSE: DROP TRIGGER connectors.TR_RelationalIntrospectionJobs_LinkLoginCheck; drop IX_RelationalIntrospectionJobs_LinkRevision; restore KindFields to its 0073 form and the 0073 and
--          0072 trigger bodies; drop FK_RelationalIntrospectionJobs_LinkRevision; ALTER TABLE connectors.RelationalIntrospectionJobs DROP COLUMN LinkRevisionId;
--          DELETE FROM ref.RelationalJobKindCodes WHERE JobKind = N'LinkLoginCheck' (no rows of that kind may remain).

SET QUOTED_IDENTIFIER ON;
GO

-- ===================================================================================================================
-- Reference row
-- ===================================================================================================================
INSERT INTO ref.RelationalJobKindCodes (JobKind, Description)
SELECT N'LinkLoginCheck', N'A write-rights check of a project link revision''s own login against the connection''s approved destination (no data is read)'
WHERE NOT EXISTS (SELECT 1 FROM ref.RelationalJobKindCodes k WHERE k.JobKind = N'LinkLoginCheck');
GO

-- ===================================================================================================================
-- Column and tenant-matched foreign key
-- ===================================================================================================================
IF COL_LENGTH(N'connectors.RelationalIntrospectionJobs', N'LinkRevisionId') IS NULL
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD LinkRevisionId UNIQUEIDENTIFIER NULL;
GO

IF OBJECT_ID(N'connectors.FK_RelationalIntrospectionJobs_LinkRevision', N'F') IS NULL
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD CONSTRAINT FK_RelationalIntrospectionJobs_LinkRevision
        FOREIGN KEY (TenantId, LinkRevisionId) REFERENCES connectors.ProjectConnectionLinkRevisions (TenantId, RevisionId);
GO

-- ===================================================================================================================
-- Kind-fields CHECK (replaces the 0073 form)
-- ===================================================================================================================
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_KindFields' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs')
           AND definition NOT LIKE N'%LinkLoginCheck%')
    ALTER TABLE connectors.RelationalIntrospectionJobs DROP CONSTRAINT CK_RelationalIntrospectionJobs_KindFields;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RelationalIntrospectionJobs_KindFields' AND parent_object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    ALTER TABLE connectors.RelationalIntrospectionJobs ADD CONSTRAINT CK_RelationalIntrospectionJobs_KindFields CHECK (
        (JobKind = N'Introspection' AND WarningCodes IS NULL AND TestedTargetSha256 IS NULL AND LinkRevisionId IS NULL)
     OR (JobKind = N'Test' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL AND LinkRevisionId IS NULL)
     OR (JobKind = N'QueryTest' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL AND WarningCodes IS NULL AND TestedTargetSha256 IS NULL AND LinkRevisionId IS NULL)
     OR (JobKind = N'LinkLoginCheck' AND ProposalJson IS NULL AND ObjectCount IS NULL AND ColumnCount IS NULL AND Truncated IS NULL AND LinkRevisionId IS NOT NULL));
GO

-- ===================================================================================================================
-- Triggers
-- ===================================================================================================================

-- A LinkLoginCheck job names a link revision of THIS connection that has a login pair. (Tenant match: the foreign key; kind/NULL match: the CHECK.)
CREATE OR ALTER TRIGGER connectors.TR_RelationalIntrospectionJobs_LinkLoginCheck
ON connectors.RelationalIntrospectionJobs
AFTER INSERT
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.RevisionId = i.LinkRevisionId
        INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId
        WHERE i.JobKind = N'LinkLoginCheck' AND l.ConnectionId <> i.ConnectionId)
        THROW 50554, 'connectors.RelationalIntrospectionJobs: the link revision belongs to a link of another connection.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.RevisionId = i.LinkRevisionId
        WHERE i.JobKind = N'LinkLoginCheck' AND r.CredentialScopeName IS NULL)
        THROW 50555, 'connectors.RelationalIntrospectionJobs: the link revision has no login pair to check.', 1;
END;
GO

-- The binding is written once, by the Runner, at completion: NULL -> value only, on a Test or LinkLoginCheck job. No INSERT may carry a value.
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
               OR (d.TestedTargetSha256 IS NULL AND i.TestedTargetSha256 IS NOT NULL AND i.JobKind NOT IN (N'Test', N'LinkLoginCheck')))
            THROW 50553, 'connectors.RelationalIntrospectionJobs: the tested target hash can only be set once, on a Test or LinkLoginCheck job.', 1;
    END;
END;
GO

-- The job's identity never changes after the insert; LinkRevisionId (which login it checks) now belongs to it. Same error number as 0052.
CREATE OR ALTER TRIGGER connectors.TR_RelationalIntrospectionJobs_IdentityImmutable
ON connectors.RelationalIntrospectionJobs
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(JobId) OR UPDATE(TenantId) OR UPDATE(ConnectionId) OR UPDATE(RevisionId) OR UPDATE(RequestedBy) OR UPDATE(RequestedAt) OR UPDATE(JobKind) OR UPDATE(LinkRevisionId)
        THROW 50473, 'connectors.RelationalIntrospectionJobs: the job, tenant, connection, revision, requester, kind and link revision cannot change.', 1;
END;
GO

-- ===================================================================================================================
-- Evidence lookup index (the approval's "latest finished check of this link revision"; also supports the foreign key)
-- ===================================================================================================================
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RelationalIntrospectionJobs_LinkRevision' AND object_id = OBJECT_ID(N'connectors.RelationalIntrospectionJobs'))
    CREATE INDEX IX_RelationalIntrospectionJobs_LinkRevision ON connectors.RelationalIntrospectionJobs (TenantId, LinkRevisionId)
        INCLUDE ([Status], OutcomeCode, CompletedAt, TestedTargetSha256, WarningCodes) WHERE LinkRevisionId IS NOT NULL;
GO

-- ===================================================================================================================
-- Deny-only role restrictions (the roles may not exist in every database)
-- ===================================================================================================================
IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.RelationalIntrospectionJobs (LinkRevisionId) TO runner_restrictions;
END
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY UPDATE ON connectors.RelationalIntrospectionJobs (LinkRevisionId) TO platform_api_restrictions;
END
GO
