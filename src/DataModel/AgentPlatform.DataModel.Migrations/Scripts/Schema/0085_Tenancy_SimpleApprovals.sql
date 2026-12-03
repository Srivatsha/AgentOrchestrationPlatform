-- File: 0085_Tenancy_SimpleApprovals.sql
-- build-simple-approvals (owner decision 2026-12-02: "just one person approval"). One approval per item by any one OTHER person; the extra third-person rules are removed; a tenant
-- setting "Require a second person" (default ON) that a tenant Admin can turn off to allow audited self-approval; a connection's first project link is approved in the same step.
--
-- Objects created
--   tenancy.TenantApprovalSettings          One row per tenant: RequireSecondPerson BIT (1 = the maker may not approve their own item), UpdatedAt, UpdatedByUserId. SEEDED here with 1 for every existing
--                                           tenant (data, not a code constant). A tenant with no row is treated as 1 by the application and by every trigger below (fail closed): a row is the ONLY way to turn it off.
--   connectors.ConnectionSubmissionLinks    The project link requested together with a connection submission: SubmissionId -> the link and its Pending revision. One Approve activates both.
--   connectors.TR_ConnectionSubmissions_LinkFollow  A submission that leaves Pending as Withdrawn or Superseded (every path: withdraw, a later save, a resubmission) withdraws its tied link revision
--                                           and removes the link that never had an approved revision. An approved submission's link is approved by the approval transaction itself.
--   connectors.TR_ProjectConnectionLinkRevisions_Decider  THROW 50526: a link revision moving from Pending to Approved or Rejected by its requester is refused while the tenant requires a second person.
--
-- Triggers recreated (CREATE OR ALTER; every other check of each body is kept verbatim from the live definition) so they enforce ONLY "the approver is not the maker" and READ the setting:
--   agents.TR_AgentVersions_PublishedImmutable      50324  publisher = author of the version, refused only while the setting is on. (sp_settriggerorder First is applied again.)
--   agents.TR_AgentVersions_CapabilityMakerChecker  50348  same, for capabilities that write or use secure text.
--   agents.TR_ToolVersions_PublishGuard             50336  same, for a tool version (the captured-identity check 50335 is unchanged).
--   connectors.TR_ConnectorDefinitionVersions_Guard 50354  publisher = author, refused only while the setting is on.
--   connectors.TR_ConnectionRevisions_Guard         50365  activator = author of the revision, refused only while the setting is on.
--   connectors.TR_ConnectionRevisions_Wizard        50495  the CONTRIBUTOR exclusion is gone: the activator may not be the SUBMITTER of the pending submission (only while the setting is on).
--   connectors.TR_ConnectionSubmissions_Guard       50494  the CONTRIBUTOR exclusion is gone: the approver may not be the SUBMITTER (only while the setting is on).
-- Triggers dropped:
--   agents.TR_AgentVersions_PublisherAuthoredTool   50327  "the publisher authored a pinned tool, so cannot publish the agent": removed by the owner.
-- Constraints replaced (a CHECK cannot read a setting):
--   connectors.ConnectionSubmissions.CK_ConnectionSubmissions_ApproverNotSubmitter  dropped; TR_ConnectionSubmissions_Guard (50494) now enforces it, gated by the setting.
--   connectors.ProjectConnectionLinkRevisions.CK_ProjectConnectionLinkRevisions_Decision  re-added WITHOUT the "DecidedBy <> RequestedBy" clause; TR_ProjectConnectionLinkRevisions_Decider (50526) enforces it, gated.
-- The contributor tables (ConnectionDraftContributors, DefinitionDraftContributors) are untouched and keep filling for history and display.
--
-- Promotion: registry.TenantPromotionPolicy.RequireMakerChecker is folded into the one setting. "If either the old value or the new default says require, require": the new default is ON and every tenant is
-- seeded ON, so every tenant requires a second person after this migration whatever the old row said; the old table is left in place (history) and is no longer read.
-- Grants: none needed. app_role holds SELECT, INSERT, UPDATE, DELETE on SCHEMA::tenancy and SCHEMA::connectors (0011, 0045).
-- Idempotent (OBJECT_ID / INDEX guards, CREATE OR ALTER, DROP ... IF EXISTS, name-guarded seed). One DDL step per batch.
-- REVERSE: restore the bodies of 0033/0034/0045/0054/0082/0083 triggers and the two constraints, DROP the two new triggers and tables.

IF OBJECT_ID(N'tenancy.TenantApprovalSettings', N'U') IS NULL
BEGIN
    CREATE TABLE tenancy.TenantApprovalSettings (
        TenantId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_TenantApprovalSettings PRIMARY KEY CONSTRAINT FK_TenantApprovalSettings_Tenant REFERENCES tenancy.Tenants (TenantId),
        RequireSecondPerson BIT              NOT NULL CONSTRAINT DF_TenantApprovalSettings_Require DEFAULT 1,
        UpdatedAt           DATETIME2        NOT NULL CONSTRAINT DF_TenantApprovalSettings_UpdatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId     UNIQUEIDENTIFIER NULL CONSTRAINT FK_TenantApprovalSettings_User REFERENCES tenancy.Users (UserId)
    );
END
GO

-- The seed: every existing tenant requires a second person (the owner's default). Name-guarded, so a re-run never overwrites a tenant's later choice.
INSERT INTO tenancy.TenantApprovalSettings (TenantId, RequireSecondPerson)
SELECT t.TenantId, 1
FROM tenancy.Tenants t
WHERE NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = t.TenantId);
GO

-- ===================================================================================================================
-- Agents
-- ===================================================================================================================
-- The 0064 body verbatim, except the last check: the author may publish only when the tenant has turned "Require a second person" off.
CREATE OR ALTER TRIGGER agents.TR_AgentVersions_PublishedImmutable
ON agents.AgentVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status = 'Published')
        THROW 50321, 'agents.AgentVersions: a Published version is immutable.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.AgentVersionId = i.AgentVersionId
        WHERE i.Status = 'Published'
          AND (d.AgentId <> i.AgentId
            OR d.VersionNumber <> i.VersionNumber
            OR d.SystemInstructions COLLATE Latin1_General_BIN2 <> i.SystemInstructions COLLATE Latin1_General_BIN2 OR DATALENGTH(d.SystemInstructions) <> DATALENGTH(i.SystemInstructions)
            OR ISNULL(d.ModelAlias, N'') COLLATE Latin1_General_BIN2 <> ISNULL(i.ModelAlias, N'') COLLATE Latin1_General_BIN2 OR DATALENGTH(d.ModelAlias) <> DATALENGTH(i.ModelAlias)
            OR (d.ModelAlias IS NULL AND i.ModelAlias IS NOT NULL)
            OR (d.ModelAlias IS NOT NULL AND i.ModelAlias IS NULL)
            OR d.MaxIterations <> i.MaxIterations
            OR d.MaxContextTokens <> i.MaxContextTokens
            OR d.MaxToolCallsPerResponse <> i.MaxToolCallsPerResponse
            OR d.MaxToolCallsPerNode <> i.MaxToolCallsPerNode
            OR (d.InputSchemaJson IS NULL AND i.InputSchemaJson IS NOT NULL)
            OR (d.InputSchemaJson IS NOT NULL AND i.InputSchemaJson IS NULL)
            OR d.InputSchemaJson COLLATE Latin1_General_BIN2 <> i.InputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.InputSchemaJson) <> DATALENGTH(i.InputSchemaJson)
            OR (d.OutputSchemaJson IS NULL AND i.OutputSchemaJson IS NOT NULL)
            OR (d.OutputSchemaJson IS NOT NULL AND i.OutputSchemaJson IS NULL)
            OR d.OutputSchemaJson COLLATE Latin1_General_BIN2 <> i.OutputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.OutputSchemaJson) <> DATALENGTH(i.OutputSchemaJson)
            OR (d.ToolResultWindow IS NULL AND i.ToolResultWindow IS NOT NULL)
            OR (d.ToolResultWindow IS NOT NULL AND i.ToolResultWindow IS NULL)
            OR d.ToolResultWindow <> i.ToolResultWindow
            OR d.AuthoredBy <> i.AuthoredBy))
        THROW 50322, 'agents.AgentVersions: content cannot change while publishing.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN agents.AgentVersionTools avt ON avt.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId
        WHERE i.Status = 'Published' AND tv.Status <> 'Published')
        THROW 50323, 'agents.AgentVersions: every pinned tool version must be Published first.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN agents.Agents a ON a.AgentId = i.AgentId
        WHERE i.Status = 'Published'
          AND i.PublishedBy = i.AuthoredBy
          AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = a.TenantId AND s.RequireSecondPerson = 0)
          AND EXISTS (
                SELECT 1
                FROM agents.AgentVersionTools avt
                INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId
                WHERE avt.AgentVersionId = i.AgentVersionId
                  AND (tv.SideEffect = 'Write' OR tv.CredentialScopeName IS NOT NULL)))
        THROW 50324, 'agents.AgentVersions: the author cannot publish a version whose tools write or need a credential scope.', 1;
END;
GO

-- CREATE OR ALTER on a trigger that holds the First order drops the order: set it again, exactly as 0034, 0038, 0048 and 0064 do.
EXEC sp_settriggerorder @triggername = N'agents.TR_AgentVersions_PublishedImmutable', @order = N'First', @stmttype = N'UPDATE';
GO

-- The owner removed this rule: the publisher of an agent version may have authored a pinned tool version.
DROP TRIGGER IF EXISTS agents.TR_AgentVersions_PublisherAuthoredTool;
GO

CREATE OR ALTER TRIGGER agents.TR_AgentVersions_CapabilityMakerChecker
ON agents.AgentVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.Agents a ON a.AgentId = i.AgentId
        WHERE i.Status = 'Published' AND d.Status = 'Draft'
          AND i.PublishedBy = i.AuthoredBy
          AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = a.TenantId AND s.RequireSecondPerson = 0)
          AND EXISTS (
              SELECT 1 FROM agents.AgentVersionCapabilities c
              WHERE c.AgentVersionId = i.AgentVersionId
                AND (c.SecureTextAssetName IS NOT NULL
                     OR EXISTS (
                         SELECT 1 FROM OPENJSON(c.AllowedOperations) j
                         WHERE NOT EXISTS (
                             SELECT 1 FROM ref.CapabilityOperations co
                             WHERE co.CapabilityKey = c.CapabilityKey AND co.OperationKey = j.[value] COLLATE Latin1_General_BIN2 AND co.IsWrite = 0)))))
        THROW 50348, 'agents.AgentVersions: the author cannot publish a version whose capabilities write or use secure text.', 1;
END;
GO

CREATE OR ALTER TRIGGER agents.TR_ToolVersions_PublishGuard
ON agents.ToolVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.ToolVersionId = i.ToolVersionId
        INNER JOIN agents.Tools t ON t.ToolId = i.ToolId
        WHERE i.Status = 'Published' AND d.Status = 'Draft'
          AND (i.CapturedToolName COLLATE Latin1_General_BIN2 <> t.Name COLLATE Latin1_General_BIN2
            OR DATALENGTH(i.CapturedToolName) <> DATALENGTH(t.Name)
            OR i.CapturedToolDescription COLLATE Latin1_General_BIN2 <> t.Description COLLATE Latin1_General_BIN2
            OR DATALENGTH(i.CapturedToolDescription) <> DATALENGTH(t.Description)))
        THROW 50335, 'agents.ToolVersions: the captured tool identity must equal the tool name and description at publish.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.ToolVersionId = i.ToolVersionId
        INNER JOIN agents.Tools t ON t.ToolId = i.ToolId
        WHERE i.Status = 'Published' AND d.Status = 'Draft'
          AND i.PublishedBy = i.AuthoredBy
          AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = t.TenantId AND s.RequireSecondPerson = 0)
          AND (i.SideEffect = 'Write' OR i.CredentialScopeName IS NOT NULL))
        THROW 50336, 'agents.ToolVersions: the author cannot publish a version that writes or needs a credential scope.', 1;
END;
GO

-- ===================================================================================================================
-- Connectors
-- ===================================================================================================================
-- The live body verbatim, except the last check: the publisher may be the author only when the tenant has turned "Require a second person" off.
CREATE OR ALTER TRIGGER connectors.TR_ConnectorDefinitionVersions_Guard
ON connectors.ConnectorDefinitionVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(DefinitionVersionId)
        THROW 50357, 'connectors.ConnectorDefinitionVersions: the version id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE d.Status <> N'Draft'
          AND EXISTS (
            SELECT CONVERT(VARBINARY(MAX), d.ManifestJson), CONVERT(VARBINARY(MAX), d.ManifestSha256), d.VersionNumber, d.DefinitionId, d.TenantId, d.AuthoredBy, d.AuthoredAt, d.PublishedBy, d.PublishedAt
            EXCEPT
            SELECT CONVERT(VARBINARY(MAX), i.ManifestJson), CONVERT(VARBINARY(MAX), i.ManifestSha256), i.VersionNumber, i.DefinitionId, i.TenantId, i.AuthoredBy, i.AuthoredAt, i.PublishedBy, i.PublishedAt))
        THROW 50352, 'connectors.ConnectorDefinitionVersions: a Published or later version cannot change its content.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE (CASE d.Status WHEN N'Draft' THEN 0 WHEN N'Published' THEN 1 WHEN N'Deprecated' THEN 2 ELSE 3 END)
            > (CASE i.Status WHEN N'Draft' THEN 0 WHEN N'Published' THEN 1 WHEN N'Deprecated' THEN 2 ELSE 3 END))
        THROW 50353, 'connectors.ConnectorDefinitionVersions: the status can only move forward.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE d.Status = N'Draft' AND i.Status <> N'Draft'
          AND EXISTS (
            SELECT CONVERT(VARBINARY(MAX), d.ManifestJson), d.VersionNumber, d.DefinitionId, d.TenantId, d.AuthoredBy, d.AuthoredAt
            EXCEPT
            SELECT CONVERT(VARBINARY(MAX), i.ManifestJson), i.VersionNumber, i.DefinitionId, i.TenantId, i.AuthoredBy, i.AuthoredAt))
        THROW 50358, 'connectors.ConnectorDefinitionVersions: content cannot change while publishing.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.DefinitionVersionId = d.DefinitionVersionId
        WHERE d.Status = N'Draft' AND i.Status IN (N'Published', N'Deprecated') AND i.PublishedBy = i.AuthoredBy
          AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = i.TenantId AND s.RequireSecondPerson = 0))
        THROW 50354, 'connectors.ConnectorDefinitionVersions: the publisher cannot be the author of the version.', 1;
END;
GO

CREATE OR ALTER TRIGGER connectors.TR_ConnectionRevisions_Guard
ON connectors.ConnectionRevisions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF UPDATE(RevisionId)
        THROW 50369, 'connectors.ConnectionRevisions: the revision id cannot change.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status <> i.Status
          AND NOT ((d.Status = N'Draft' AND i.Status IN (N'Active', N'Discarded')) OR (d.Status = N'Active' AND i.Status = N'Superseded')))
        THROW 50364, 'connectors.ConnectionRevisions: illegal status transition.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status <> N'Draft'
          AND EXISTS (
            SELECT d.ConnectionId, d.TenantId, d.RevisionNumber, CONVERT(VARBINARY(MAX), d.BaseUrl), CONVERT(VARBINARY(MAX), d.ParametersJson),
                   CONVERT(VARBINARY(MAX), d.CredentialTargetType), CONVERT(VARBINARY(MAX), d.CredentialScopeName), d.MaxRecordsPerCall,
                   d.AuthoredBy, d.AuthoredAt, d.ActivatedBy, d.ActivatedAt
            EXCEPT
            SELECT i.ConnectionId, i.TenantId, i.RevisionNumber, CONVERT(VARBINARY(MAX), i.BaseUrl), CONVERT(VARBINARY(MAX), i.ParametersJson),
                   CONVERT(VARBINARY(MAX), i.CredentialTargetType), CONVERT(VARBINARY(MAX), i.CredentialScopeName), i.MaxRecordsPerCall,
                   i.AuthoredBy, i.AuthoredAt, i.ActivatedBy, i.ActivatedAt))
        THROW 50363, 'connectors.ConnectionRevisions: an Active, Superseded or Discarded revision is immutable.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status = N'Draft' AND i.Status = N'Active'
          AND EXISTS (
            SELECT d.ConnectionId, d.TenantId, d.RevisionNumber, CONVERT(VARBINARY(MAX), d.BaseUrl), CONVERT(VARBINARY(MAX), d.ParametersJson),
                   CONVERT(VARBINARY(MAX), d.CredentialTargetType), CONVERT(VARBINARY(MAX), d.CredentialScopeName), d.MaxRecordsPerCall, d.AuthoredBy, d.AuthoredAt
            EXCEPT
            SELECT i.ConnectionId, i.TenantId, i.RevisionNumber, CONVERT(VARBINARY(MAX), i.BaseUrl), CONVERT(VARBINARY(MAX), i.ParametersJson),
                   CONVERT(VARBINARY(MAX), i.CredentialTargetType), CONVERT(VARBINARY(MAX), i.CredentialScopeName), i.MaxRecordsPerCall, i.AuthoredBy, i.AuthoredAt))
        THROW 50366, 'connectors.ConnectionRevisions: content cannot change while activating.', 1;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.Status = N'Draft' AND i.Status = N'Active' AND i.ActivatedBy = i.AuthoredBy
          AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = i.TenantId AND s.RequireSecondPerson = 0))
        THROW 50365, 'connectors.ConnectionRevisions: the activator cannot be the author of the revision.', 1;
END;
GO

-- The 0054 body, except the last check: the CONTRIBUTOR exclusion is gone; the activator may not be the SUBMITTER of the pending submission (only while the tenant requires a second person).
-- Contributors are still recorded here (history and display).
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

    -- Backstop of the one-approval rule: the activator of a revision cannot be the person who submitted it (unless the tenant allows self-approval).
    IF EXISTS (SELECT 1 FROM inserted i INNER JOIN deleted d ON d.RevisionId = i.RevisionId
               WHERE i.Status = N'Active' AND d.Status = N'Draft' AND i.ActivatedBy IS NOT NULL
                 AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings st WHERE st.TenantId = i.TenantId AND st.RequireSecondPerson = 0)
                 AND EXISTS (SELECT 1 FROM connectors.ConnectionSubmissions s
                             WHERE s.RevisionId = i.RevisionId AND s.Status = N'Pending' AND s.SubmittedBy = i.ActivatedBy))
        THROW 50495, 'connectors.ConnectionRevisions: the person who submitted the revision cannot activate it.', 1;
END;
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ConnectionSubmissions_ApproverNotSubmitter' AND parent_object_id = OBJECT_ID(N'connectors.ConnectionSubmissions'))
    ALTER TABLE connectors.ConnectionSubmissions DROP CONSTRAINT CK_ConnectionSubmissions_ApproverNotSubmitter;
GO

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

    -- Approved needs a decider who is not the submitter, unless the tenant has turned "Require a second person" off. (Contributors are no longer excluded.)
    IF EXISTS (SELECT 1 FROM inserted i
               WHERE i.Status = N'Approved' AND i.DecidedBy = i.SubmittedBy
                 AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings st WHERE st.TenantId = i.TenantId AND st.RequireSecondPerson = 0))
        THROW 50494, 'connectors.ConnectionSubmissions: the person who submitted the connection cannot approve it.', 1;
END;
GO

-- ===================================================================================================================
-- The first project link, requested with the connection
-- ===================================================================================================================
IF OBJECT_ID(N'connectors.ConnectionSubmissionLinks', N'U') IS NULL
BEGIN
    CREATE TABLE connectors.ConnectionSubmissionLinks (
        SubmissionId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ConnectionSubmissionLinks PRIMARY KEY CONSTRAINT FK_ConnectionSubmissionLinks_Submission REFERENCES connectors.ConnectionSubmissions (SubmissionId),
        TenantId     UNIQUEIDENTIFIER NOT NULL,
        LinkId       UNIQUEIDENTIFIER NOT NULL,
        RevisionId   UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_ConnectionSubmissionLinks_Revision REFERENCES connectors.ProjectConnectionLinkRevisions (RevisionId),
        CONSTRAINT UQ_ConnectionSubmissionLinks_Revision UNIQUE (RevisionId)
    );
END
GO

-- Every path that ends a Pending submission without approving it (withdraw, a later save of the revision or definition, a resubmission) withdraws the tied link revision and removes a link that never
-- had an approved revision, so no orphan request stays in the approvers' list.
CREATE OR ALTER TRIGGER connectors.TR_ConnectionSubmissions_LinkFollow
ON connectors.ConnectionSubmissions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF NOT EXISTS (SELECT 1 FROM inserted i INNER JOIN deleted d ON d.SubmissionId = i.SubmissionId WHERE d.Status = N'Pending' AND i.Status IN (N'Superseded', N'Withdrawn'))
        RETURN;

    UPDATE r SET Status = N'Withdrawn', DecidedBy = i.DecidedBy, DecidedAt = SYSUTCDATETIME()
    FROM connectors.ProjectConnectionLinkRevisions r
    INNER JOIN connectors.ConnectionSubmissionLinks sl ON sl.RevisionId = r.RevisionId AND sl.TenantId = r.TenantId
    INNER JOIN inserted i ON i.SubmissionId = sl.SubmissionId
    INNER JOIN deleted d ON d.SubmissionId = i.SubmissionId
    WHERE d.Status = N'Pending' AND i.Status IN (N'Superseded', N'Withdrawn') AND r.[Status] = N'Pending';

    UPDATE l SET RemovedBy = i.DecidedBy, RemovedAt = SYSUTCDATETIME()
    FROM connectors.ProjectConnectionLinks l
    INNER JOIN connectors.ConnectionSubmissionLinks sl ON sl.LinkId = l.LinkId AND sl.TenantId = l.TenantId
    INNER JOIN inserted i ON i.SubmissionId = sl.SubmissionId
    INNER JOIN deleted d ON d.SubmissionId = i.SubmissionId
    WHERE d.Status = N'Pending' AND i.Status IN (N'Superseded', N'Withdrawn') AND l.RemovedAt IS NULL AND l.ApprovedRevisionId IS NULL;
END;
GO

-- ===================================================================================================================
-- Project link decisions
-- ===================================================================================================================
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ProjectConnectionLinkRevisions_Decision' AND parent_object_id = OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions'))
    ALTER TABLE connectors.ProjectConnectionLinkRevisions DROP CONSTRAINT CK_ProjectConnectionLinkRevisions_Decision;
GO

-- The 0069 constraint without the "DecidedBy <> RequestedBy" clause (that is now TR_ProjectConnectionLinkRevisions_Decider, which reads the setting).
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ProjectConnectionLinkRevisions_Decision' AND parent_object_id = OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions'))
    ALTER TABLE connectors.ProjectConnectionLinkRevisions WITH CHECK ADD CONSTRAINT CK_ProjectConnectionLinkRevisions_Decision CHECK (
        (ChangeKind = N'CarriedOver' AND [Status] IN (N'Approved', N'Superseded') AND RequestedBy IS NULL AND DecidedBy IS NULL AND DecidedAt IS NOT NULL)
     OR (ChangeKind <> N'CarriedOver' AND RequestedBy IS NOT NULL AND (
            ([Status] = N'Pending' AND DecidedBy IS NULL AND DecidedAt IS NULL)
         OR ([Status] = N'Withdrawn' AND DecidedAt IS NOT NULL)
         OR ([Status] IN (N'Approved', N'Rejected', N'Superseded') AND DecidedBy IS NOT NULL AND DecidedAt IS NOT NULL))));
GO

CREATE OR ALTER TRIGGER connectors.TR_ProjectConnectionLinkRevisions_Decider
ON connectors.ProjectConnectionLinkRevisions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM deleted d
        INNER JOIN inserted i ON i.RevisionId = d.RevisionId
        WHERE d.[Status] = N'Pending' AND i.[Status] IN (N'Approved', N'Rejected')
          AND i.RequestedBy IS NOT NULL AND i.DecidedBy = i.RequestedBy
          AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = i.TenantId AND s.RequireSecondPerson = 0))
        THROW 50526, 'connectors.ProjectConnectionLinkRevisions: the requester cannot approve or reject their own request.', 1;
END;
GO
