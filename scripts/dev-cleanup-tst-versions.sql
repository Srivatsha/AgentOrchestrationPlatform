-- File: dev-cleanup-tst-versions.sql
-- The SQL core of scripts/dev-cleanup-test-data.ps1's "-TstVersions" pass (queue step 16, owner decision 2026-11-29). ONE source of truth: the script loads this file and
-- runs it once per test tenant, and tests/AgentPlatform.WebApiGateway.Tests runs the same text inside a transaction it always rolls back. DEVELOPMENT ONLY.
--
-- Purpose: tests that run in the three fixed test tenants (33333333-3333-3333-3333-000000000001, ...02, ...03) create agents, tools, connections, connector definitions
-- and workflows whose names start with "tst-" (FixedTestData.UniqueName) and publish versions of them. A published version is guarded by an immutability trigger, so the
-- project sweep and the tests themselves cannot remove it. This core removes such rows and everything that hangs off them, older than @MinAgeMinutes, in ONE tenant.
--
-- Parameters (all bound by the caller, never concatenated; the file DECLAREs none of them):
--   @TenantId       uniqueidentifier  one of the three test tenants; anything else is refused with THROW 50900.
--   @Apply          bit               0 = dry run: only reads, never disables a trigger, never changes a row; 1 = delete. Apply needs the caller's open transaction (THROW 50901).
--   @MinAgeMinutes  int               rows created less than this many minutes ago are kept (the script passes at least 60; the test passes 0 for rows it just made). Must be >= 0.
--
-- Result sets (in this order): (1) Seq, Tbl, Rows, Sample - one line per table, in deletion order (dry run: rows that would go; apply: rows that went). Sample holds up to
-- three "tst-" names, root tables only. (2) Tbl, Id, Name, Reason - roots LEFT in place because a row outside the set refers to them (Tbl 'unexpected-referencer' rows
-- are catalogue drift: a table that refers to a deleted table but is not handled here; apply refuses to run while one exists, THROW 50902).
--
-- Rules the file keeps:
--   * Roots are matched by NAME only: agents.Agents.Name, agents.Tools.Name, registry.WorkflowDefinitions.Name, connectors.Connections.Name, connectors.ConnectorDefinitions.Key
--     or DisplayName, case-sensitive binary prefix "tst-", with TenantId = @TenantId and CreatedAt older than the age limit. Rows without a name are reached only through
--     their parent (foreign key), never by a pattern of their own. Every other row is selected by a foreign key from the doomed set, so nothing of another tenant can match.
--   * A root that a row outside the set still refers to is removed from the set (fixed point, repeated until stable) and listed in result set 2 with the reason:
--     a pinned tool version of a kept agent version, an artifact, a kept connection / definition / tool version, an intake, a mailbox job, a run or a trigger fire.
--   * Children before parents. Lock order is the same in every pass: agent side, workflow side, then connector side, each child table before its parent (documented so no
--     other code path needs the opposite order). The caller holds ONE transaction per tenant; apply never calls another service.
--   * Guard triggers are paused only here, only the ones that forbid the delete or null-out used below (listed in the allowlist), re-enabled at the end of the same
--     transaction. DISABLE/ENABLE TRIGGER is transactional: an error (XACT_ABORT ON) rolls the whole tenant back and the triggers are enabled again. The catalogue is
--     checked first: an enabled delete trigger (or update trigger, on the three tables updated) that is NOT in the allowlist stops the run (THROW 50903) before any change.
--
-- Guard triggers of the platform (every DML trigger found in the migrations; D = fires on DELETE, U = UPDATE, I = INSERT; "paused" = this core pauses it):
--   agents.AgentVersions: TR_AgentVersions_PublishedNotDeletable (D, paused), _PublishedImmutable (U), _NotInsertedPublished (I), _PublisherAuthoredTool (U), _CapabilityMakerChecker (U)
--   agents.AgentVersionTools: TR_AgentVersionTools_Guard (IUD, paused)
--   agents.AgentVersionCapabilities: TR_AgentVersionCapabilities_Guard (IUD, paused; build-capabilities-17a, migration 0082)
--   agents.ToolVersions: TR_ToolVersions_PublishedNotDeletable (D, paused), _PublishedImmutable (U), _NotInsertedPublished (I), _PublishGuard (U), _DefinitionPinGuard (IU)
--   artifacts.Artifacts: TR_Artifacts_Guard (IU)                       queues.QueueItems: TR_QueueItems_InputMetadataImmutable (U)
--   registry.WorkflowVersions: TR_WorkflowVersions_ImmutableGraphDocument (U)
--   connectors.Connections: TR_Connections_Guard (IU, paused for the ActiveRevisionId null-out)
--   connectors.ConnectionRevisions: TR_ConnectionRevisions_NotDeletable (D, paused), _Guard (U), _NotInsertedActive (I), _Wizard (IU)
--   connectors.ConnectionSubmissions: TR_ConnectionSubmissions_Guard (U)
--   connectors.ConnectorDefinitions: TR_ConnectorDefinitions_IdentityImmutable (U, paused for the OwnerConnectionId null-out), _OwnerGuard (IU, paused likewise)
--   connectors.ConnectorDefinitionVersions: TR_ConnectorDefinitionVersions_NotDeletable (D, paused), _Guard (U), _NotInsertedPublished (I), _Wizard (IU)
--   connectors.MailboxConnectionDetails: TR_MailboxConnectionDetails_DraftOnly (IU)
--   connectors.RelationalConnectionDetails: TR_RelationalConnectionDetails_NotDeletable (D, paused), _DraftOnly (IU), _NoChangeWhileJobOpen (U)
--   connectors.RelationalIntrospectionJobs: TR_RelationalIntrospectionJobs_IdentityImmutable (U), _LinkLoginCheck (I), _TestedTarget (IU)
--   connectors.RelationalQueryTestPayloads: TR_RelationalQueryTestPayloads_Rules (IU)    connectors.SpecImportJobs: TR_SpecImportJobs_IdentityImmutable (U)
--   connectors.ProjectConnectionLinks: TR_ProjectConnectionLinks_Guard (IU, paused for the ApprovedRevisionId null-out)
--   connectors.ProjectConnectionLinkRevisions: _InsertGuard (I), _Immutable (U)          connectors.ProjectConnectionLinkOperations: _Guard (IU)
--   security.CredentialScopeAllowedHosts: TR_CredentialScopeAllowedHosts_Rules (IU)
--   audit.* has its own append-only protection and is never touched here.

SET NOCOUNT ON;
SET XACT_ABORT ON;

-- 0. Preconditions ---------------------------------------------------------------------------------------------------------------------------------------------------
-- Steps: refuse any database but AgentPlatformOwnerTest (the only database the .ps1 and the tests ever point this at; AgentPlatformDev and any other name, or an empty one,
-- are refused); refuse any tenant but the three constants; refuse a negative age; refuse apply outside a caller transaction.
IF ISNULL(DB_NAME(), N'') COLLATE Latin1_General_100_BIN2 <> N'AgentPlatformOwnerTest'
    THROW 50900, 'dev-cleanup-tst-versions: this core runs only against the AgentPlatformOwnerTest database.', 1;
IF @TenantId NOT IN (CONVERT(uniqueidentifier, '33333333-3333-3333-3333-000000000001'), CONVERT(uniqueidentifier, '33333333-3333-3333-3333-000000000002'), CONVERT(uniqueidentifier, '33333333-3333-3333-3333-000000000003'))
    THROW 50900, 'dev-cleanup-tst-versions: only the three fixed test tenants (33333333-3333-3333-3333-00000000000[1-3]) may be cleaned.', 1;
IF @MinAgeMinutes < 0
    THROW 50900, 'dev-cleanup-tst-versions: MinAgeMinutes must not be negative.', 1;
IF @Apply = 1 AND @@TRANCOUNT = 0
    THROW 50901, 'dev-cleanup-tst-versions: apply must run inside the caller''s transaction (one transaction per tenant).', 1;

DECLARE @Cutoff datetime2(7) = DATEADD(MINUTE, -@MinAgeMinutes, SYSUTCDATETIME());

DROP TABLE IF EXISTS #Report, #Blocked, #Ag, #Tl, #Wf, #Cn, #Df, #AV, #TV, #CR, #DV, #Lk, #LR, #Jb, #WV, #Tg, #Cs;
-- Report and blocked lists, and the root sets: a name-matched root per table, old enough, in this tenant only.
CREATE TABLE #Report (Seq int IDENTITY(1, 1) NOT NULL, Tbl nvarchar(128) NOT NULL, [Rows] bigint NOT NULL, Sample nvarchar(600) NULL);
CREATE TABLE #Blocked (Tbl nvarchar(128) NOT NULL, Id uniqueidentifier NULL, Name nvarchar(400) NULL, Reason nvarchar(300) NOT NULL);
CREATE TABLE #Ag (AgentId uniqueidentifier NOT NULL PRIMARY KEY, Name nvarchar(400) NOT NULL);
CREATE TABLE #Tl (ToolId uniqueidentifier NOT NULL PRIMARY KEY, Name nvarchar(400) NOT NULL);
CREATE TABLE #Wf (WorkflowId uniqueidentifier NOT NULL PRIMARY KEY, Name nvarchar(400) NOT NULL);
CREATE TABLE #Cn (ConnectionId uniqueidentifier NOT NULL PRIMARY KEY, Name nvarchar(400) NOT NULL);
CREATE TABLE #Df (DefinitionId uniqueidentifier NOT NULL PRIMARY KEY, Name nvarchar(400) NOT NULL);

INSERT #Ag (AgentId, Name) SELECT a.AgentId, a.Name FROM agents.Agents a
    WHERE a.TenantId = @TenantId AND a.Name COLLATE Latin1_General_100_BIN2 LIKE N'tst-%' AND a.CreatedAt < @Cutoff;
INSERT #Tl (ToolId, Name) SELECT t.ToolId, t.Name FROM agents.Tools t
    WHERE t.TenantId = @TenantId AND t.Name COLLATE Latin1_General_100_BIN2 LIKE N'tst-%' AND t.CreatedAt < @Cutoff;
INSERT #Wf (WorkflowId, Name) SELECT w.WorkflowId, w.Name FROM registry.WorkflowDefinitions w
    WHERE w.TenantId = @TenantId AND w.Name COLLATE Latin1_General_100_BIN2 LIKE N'tst-%' AND w.CreatedAt < @Cutoff;
INSERT #Cn (ConnectionId, Name) SELECT c.ConnectionId, c.Name FROM connectors.Connections c
    WHERE c.TenantId = @TenantId AND c.Name COLLATE Latin1_General_100_BIN2 LIKE N'tst-%' AND c.CreatedAt < @Cutoff;
INSERT #Df (DefinitionId, Name) SELECT d.DefinitionId, COALESCE(d.DisplayName, d.[Key]) FROM connectors.ConnectorDefinitions d
    WHERE d.TenantId = @TenantId AND d.CreatedAt < @Cutoff
      AND (d.[Key] COLLATE Latin1_General_100_BIN2 LIKE N'tst-%' OR d.DisplayName COLLATE Latin1_General_100_BIN2 LIKE N'tst-%');

-- 1. Blocked roots, to a fixed point ------------------------------------------------------------------------------------------------------------------------------------
-- Steps: repeat the passes below until none removes a root (each pass can only shrink the sets, so it ends; a 20-pass cap THROWs if it somehow does not).
-- A removed root is recorded in #Blocked with the reason and stays in the database untouched.
DECLARE @Changed int = 1, @Pass int = 0;
WHILE @Changed > 0
BEGIN
    SET @Changed = 0; SET @Pass += 1;
    IF @Pass > 20 THROW 50904, 'dev-cleanup-tst-versions: the blocked-root passes did not settle.', 1;

    -- A tool stays when a pinned tool version of an agent version that is NOT being deleted still uses one of its versions, or an artifact refers to one.
    DELETE t OUTPUT N'agents.Tools', deleted.ToolId, deleted.Name, N'a version of this tool is pinned by an agent version that is kept, or an artifact refers to it' INTO #Blocked (Tbl, Id, Name, Reason)
    FROM #Tl t
    WHERE EXISTS (SELECT 1 FROM agents.ToolVersions tv
                  WHERE tv.ToolId = t.ToolId
                    AND (EXISTS (SELECT 1 FROM agents.AgentVersionTools avt JOIN agents.AgentVersions av ON av.AgentVersionId = avt.AgentVersionId
                                 WHERE avt.ToolVersionId = tv.ToolVersionId AND av.AgentId NOT IN (SELECT AgentId FROM #Ag))
                         OR EXISTS (SELECT 1 FROM artifacts.Artifacts ar WHERE ar.ToolVersionId = tv.ToolVersionId)));
    SET @Changed += @@ROWCOUNT;

    -- A connection stays when a kept tool version, a kept definition (as owner), an intake or a mailbox job refers to it.
    DELETE c OUTPUT N'connectors.Connections', deleted.ConnectionId, deleted.Name, N'a tool version, definition, intake or mailbox job that is kept refers to this connection' INTO #Blocked (Tbl, Id, Name, Reason)
    FROM #Cn c
    WHERE EXISTS (SELECT 1 FROM agents.ToolVersions tv WHERE tv.ConnectionId = c.ConnectionId AND tv.ToolId NOT IN (SELECT ToolId FROM #Tl))
       OR EXISTS (SELECT 1 FROM connectors.ConnectorDefinitions d WHERE d.OwnerConnectionId = c.ConnectionId AND d.DefinitionId NOT IN (SELECT DefinitionId FROM #Df))
       OR EXISTS (SELECT 1 FROM intake.Intakes i WHERE i.ConnectionId = c.ConnectionId)
       OR EXISTS (SELECT 1 FROM intake.MailboxJobs j WHERE j.ConnectionId = c.ConnectionId)
       OR EXISTS (SELECT 1 FROM agents.AgentVersionCapabilities vc JOIN agents.AgentVersions av ON av.AgentVersionId = vc.AgentVersionId WHERE vc.ConnectionId = c.ConnectionId AND av.AgentId NOT IN (SELECT AgentId FROM #Ag));
    SET @Changed += @@ROWCOUNT;

    -- A definition stays when a kept connection uses it, a kept tool version pins one of its versions, or a kept connection's submission names one of its versions.
    DELETE d OUTPUT N'connectors.ConnectorDefinitions', deleted.DefinitionId, deleted.Name, N'a connection, tool version or submission that is kept refers to this definition' INTO #Blocked (Tbl, Id, Name, Reason)
    FROM #Df d
    WHERE EXISTS (SELECT 1 FROM connectors.Connections c WHERE c.DefinitionId = d.DefinitionId AND c.ConnectionId NOT IN (SELECT ConnectionId FROM #Cn))
       OR EXISTS (SELECT 1 FROM connectors.ConnectorDefinitionVersions dv
                  WHERE dv.DefinitionId = d.DefinitionId
                    AND (EXISTS (SELECT 1 FROM agents.ToolVersions tv WHERE tv.ConnectorDefinitionVersionId = dv.DefinitionVersionId AND tv.ToolId NOT IN (SELECT ToolId FROM #Tl))
                         OR EXISTS (SELECT 1 FROM connectors.ConnectionSubmissions s WHERE s.DefinitionVersionId = dv.DefinitionVersionId AND s.ConnectionId NOT IN (SELECT ConnectionId FROM #Cn))));
    SET @Changed += @@ROWCOUNT;

    -- A workflow stays when a run refers to one of its versions, or a run or queue item run refers to one of its triggers (the run history is the project sweep's).
    DELETE w OUTPUT N'registry.WorkflowDefinitions', deleted.WorkflowId, deleted.Name, N'a run (or a run started by one of its triggers) refers to this workflow' INTO #Blocked (Tbl, Id, Name, Reason)
    FROM #Wf w
    WHERE EXISTS (SELECT 1 FROM registry.WorkflowVersions wv JOIN execution.RunHistory r ON r.WorkflowVersionId = wv.WorkflowVersionId WHERE wv.WorkflowId = w.WorkflowId)
       OR EXISTS (SELECT 1 FROM registry.Triggers tg WHERE tg.WorkflowId = w.WorkflowId
                  AND (EXISTS (SELECT 1 FROM execution.RunHistory r WHERE r.TriggerId = tg.TriggerId) OR EXISTS (SELECT 1 FROM queues.QueueItemRuns q WHERE q.TriggerId = tg.TriggerId)));
    SET @Changed += @@ROWCOUNT;
END;

-- 2. Derived key sets (foreign-key children of the surviving roots) -----------------------------------------------------------------------------------------------
CREATE TABLE #AV (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #TV (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #CR (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #DV (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #Lk (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #LR (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #Jb (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #WV (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #Tg (Id uniqueidentifier NOT NULL PRIMARY KEY);
CREATE TABLE #Cs (Id uniqueidentifier NOT NULL PRIMARY KEY);
INSERT #AV SELECT av.AgentVersionId FROM agents.AgentVersions av WHERE av.AgentId IN (SELECT AgentId FROM #Ag);
INSERT #TV SELECT tv.ToolVersionId FROM agents.ToolVersions tv WHERE tv.ToolId IN (SELECT ToolId FROM #Tl);
INSERT #CR SELECT r.RevisionId FROM connectors.ConnectionRevisions r WHERE r.ConnectionId IN (SELECT ConnectionId FROM #Cn) AND r.TenantId = @TenantId;
INSERT #DV SELECT v.DefinitionVersionId FROM connectors.ConnectorDefinitionVersions v WHERE v.DefinitionId IN (SELECT DefinitionId FROM #Df) AND v.TenantId = @TenantId;
INSERT #Lk SELECT l.LinkId FROM connectors.ProjectConnectionLinks l WHERE l.ConnectionId IN (SELECT ConnectionId FROM #Cn) AND l.TenantId = @TenantId;
INSERT #LR SELECT lr.RevisionId FROM connectors.ProjectConnectionLinkRevisions lr WHERE lr.LinkId IN (SELECT Id FROM #Lk) AND lr.TenantId = @TenantId;
INSERT #Jb SELECT j.JobId FROM connectors.RelationalIntrospectionJobs j WHERE j.ConnectionId IN (SELECT ConnectionId FROM #Cn) AND j.TenantId = @TenantId;
INSERT #WV SELECT wv.WorkflowVersionId FROM registry.WorkflowVersions wv WHERE wv.WorkflowId IN (SELECT WorkflowId FROM #Wf);
INSERT #Tg SELECT tg.TriggerId FROM registry.Triggers tg WHERE tg.WorkflowId IN (SELECT WorkflowId FROM #Wf);
INSERT #Cs SELECT s.SessionId FROM studio.ChatSessions s WHERE s.WorkflowId IN (SELECT WorkflowId FROM #Wf);

-- 3. Drift guards (read-only, run in a dry run too) -----------------------------------------------------------------------------------------------------------------
-- Steps: (a) list every table that refers by foreign key to a table deleted below but is neither deleted below nor checked in pass 1: a new table added by a later migration.
-- (b) list every enabled delete trigger on a table deleted below, and every enabled update trigger on a table updated below, that is not in the allowlist.
-- In a dry run both only appear in result set 2; with @Apply = 1 either one stops the run before anything changes.
DECLARE @Handled TABLE (Tbl nvarchar(256) NOT NULL PRIMARY KEY);
INSERT @Handled (Tbl) VALUES
    (N'agents.AgentVersionTools'), (N'agents.AgentVersionCapabilities'), (N'agents.AgentTemplateTools'), (N'agents.AgentVersions'), (N'agents.ToolVersions'), (N'agents.Agents'), (N'agents.Tools'),
    (N'studio.ChatMessages'), (N'studio.ChatSessionShares'), (N'studio.ChatSessions'), (N'studio.WorkflowComments'), (N'studio.WorkflowLayouts'),
    (N'registry.TriggerFireLog'), (N'registry.Triggers'), (N'registry.PromotionHistory'), (N'registry.WorkflowPromotions'), (N'registry.CredentialScopeDeclarations'),
    (N'registry.WorkflowVersions'), (N'registry.WorkflowDefinitions'),
    (N'connectors.ConnectionTests'), (N'connectors.ConnectionSubmissionLinks'), (N'connectors.ConnectionSubmissions'), (N'connectors.ConnectionDraftContributors'), (N'connectors.DefinitionDraftContributors'),
    (N'connectors.RelationalQueryTestPayloads'), (N'connectors.RelationalIntrospectionJobs'), (N'connectors.SpecImportJobs'),
    (N'connectors.ProjectConnectionLinkOperations'), (N'connectors.ProjectConnectionLinkRevisions'), (N'connectors.ProjectConnectionLinks'),
    (N'connectors.MailboxConnectionDetails'), (N'connectors.RelationalConnectionDetails'), (N'connectors.ConnectionRevisions'), (N'connectors.Connections'),
    (N'connectors.ConnectorDefinitionVersions'), (N'connectors.ConnectorDefinitions');
DECLARE @Checked TABLE (Tbl nvarchar(256) NOT NULL PRIMARY KEY);
INSERT @Checked (Tbl) VALUES (N'artifacts.Artifacts'), (N'intake.Intakes'), (N'intake.MailboxJobs'), (N'execution.RunHistory'), (N'queues.QueueItemRuns');

INSERT #Blocked (Tbl, Id, Name, Reason)
SELECT N'unexpected-referencer', NULL, OBJECT_SCHEMA_NAME(fk.parent_object_id) + N'.' + OBJECT_NAME(fk.parent_object_id),
       N'refers by foreign key to ' + OBJECT_SCHEMA_NAME(fk.referenced_object_id) + N'.' + OBJECT_NAME(fk.referenced_object_id) + N' but is not handled by dev-cleanup-tst-versions.sql'
FROM sys.foreign_keys fk
WHERE (OBJECT_SCHEMA_NAME(fk.referenced_object_id) + N'.' + OBJECT_NAME(fk.referenced_object_id)) IN (SELECT Tbl FROM @Handled)
  AND (OBJECT_SCHEMA_NAME(fk.parent_object_id) + N'.' + OBJECT_NAME(fk.parent_object_id)) NOT IN (SELECT Tbl FROM @Handled)
  AND (OBJECT_SCHEMA_NAME(fk.parent_object_id) + N'.' + OBJECT_NAME(fk.parent_object_id)) NOT IN (SELECT Tbl FROM @Checked);

DECLARE @Allowed TABLE (TriggerName nvarchar(256) NOT NULL PRIMARY KEY, TableName nvarchar(256) NOT NULL, ForUpdate bit NOT NULL);
INSERT @Allowed (TriggerName, TableName, ForUpdate) VALUES
    (N'agents.TR_AgentVersions_PublishedNotDeletable', N'agents.AgentVersions', 0),
    (N'agents.TR_AgentVersionTools_Guard', N'agents.AgentVersionTools', 0),
    (N'agents.TR_AgentVersionCapabilities_Guard', N'agents.AgentVersionCapabilities', 0),
    (N'agents.TR_ToolVersions_PublishedNotDeletable', N'agents.ToolVersions', 0),
    (N'connectors.TR_ConnectionRevisions_NotDeletable', N'connectors.ConnectionRevisions', 0),
    (N'connectors.TR_ConnectorDefinitionVersions_NotDeletable', N'connectors.ConnectorDefinitionVersions', 0),
    (N'connectors.TR_RelationalConnectionDetails_NotDeletable', N'connectors.RelationalConnectionDetails', 0),
    (N'connectors.TR_Connections_Guard', N'connectors.Connections', 1),
    (N'connectors.TR_ConnectorDefinitions_IdentityImmutable', N'connectors.ConnectorDefinitions', 1),
    (N'connectors.TR_ConnectorDefinitions_OwnerGuard', N'connectors.ConnectorDefinitions', 1),
    (N'connectors.TR_ProjectConnectionLinks_Guard', N'connectors.ProjectConnectionLinks', 1);
-- Tables that are updated (a null-out) below; every other handled table is only deleted from.
DECLARE @Updated TABLE (Tbl nvarchar(256) NOT NULL PRIMARY KEY);
INSERT @Updated (Tbl) VALUES (N'connectors.Connections'), (N'connectors.ConnectorDefinitions'), (N'connectors.ProjectConnectionLinks');

INSERT #Blocked (Tbl, Id, Name, Reason)
SELECT N'unexpected-referencer', NULL, OBJECT_SCHEMA_NAME(t.parent_id) + N'.' + t.name,
       N'enabled guard trigger on ' + OBJECT_SCHEMA_NAME(t.parent_id) + N'.' + OBJECT_NAME(t.parent_id) + N' is not in the allowlist of dev-cleanup-tst-versions.sql'
FROM sys.triggers t JOIN sys.trigger_events e ON e.object_id = t.object_id
WHERE t.parent_class = 1 AND t.is_disabled = 0
  AND (OBJECT_SCHEMA_NAME(t.parent_id) + N'.' + OBJECT_NAME(t.parent_id)) IN (SELECT Tbl FROM @Handled)
  AND (e.type = 3 OR (e.type = 2 AND (OBJECT_SCHEMA_NAME(t.parent_id) + N'.' + OBJECT_NAME(t.parent_id)) IN (SELECT Tbl FROM @Updated)))
  AND (OBJECT_SCHEMA_NAME(t.parent_id) + N'.' + t.name) NOT IN (SELECT TriggerName FROM @Allowed);

IF @Apply = 1 AND EXISTS (SELECT 1 FROM #Blocked WHERE Tbl = N'unexpected-referencer')
    THROW 50902, 'dev-cleanup-tst-versions: the catalogue changed (an unhandled referencing table or an unlisted guard trigger); see result set 2 in a dry run. Nothing was changed.', 1;

-- 4. Pause the allowlisted guards (apply only; transactional) --------------------------------------------------------------------------------------------------------
-- Steps: DISABLE TRIGGER inside the caller's transaction, one statement per trigger, names fixed in this file. They are enabled again in step 6.
IF @Apply = 1
BEGIN
    DISABLE TRIGGER agents.TR_AgentVersions_PublishedNotDeletable ON agents.AgentVersions;
    DISABLE TRIGGER agents.TR_AgentVersionTools_Guard ON agents.AgentVersionTools;
    DISABLE TRIGGER agents.TR_AgentVersionCapabilities_Guard ON agents.AgentVersionCapabilities;
    DISABLE TRIGGER agents.TR_ToolVersions_PublishedNotDeletable ON agents.ToolVersions;
    DISABLE TRIGGER connectors.TR_ConnectionRevisions_NotDeletable ON connectors.ConnectionRevisions;
    DISABLE TRIGGER connectors.TR_ConnectorDefinitionVersions_NotDeletable ON connectors.ConnectorDefinitionVersions;
    DISABLE TRIGGER connectors.TR_RelationalConnectionDetails_NotDeletable ON connectors.RelationalConnectionDetails;
    DISABLE TRIGGER connectors.TR_Connections_Guard ON connectors.Connections;
    DISABLE TRIGGER connectors.TR_ConnectorDefinitions_IdentityImmutable ON connectors.ConnectorDefinitions;
    DISABLE TRIGGER connectors.TR_ConnectorDefinitions_OwnerGuard ON connectors.ConnectorDefinitions;
    DISABLE TRIGGER connectors.TR_ProjectConnectionLinks_Guard ON connectors.ProjectConnectionLinks;
END;

-- 5. Deletes, children first -------------------------------------------------------------------------------------------------------------------------------------------
-- Each step is a pair on the SAME predicate: apply deletes and records @@ROWCOUNT, a dry run counts. Rows are chosen by key sets (or the tenant plus a key set), never by name.
-- 5a. Agent side: capability declarations, link rows, template links, agent versions, tool versions, agents, tools.
IF @Apply = 1 BEGIN DELETE x FROM agents.AgentVersionCapabilities x WHERE x.AgentVersionId IN (SELECT Id FROM #AV); INSERT #Report (Tbl, [Rows]) VALUES (N'agents.AgentVersionCapabilities', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'agents.AgentVersionCapabilities', COUNT_BIG(*) FROM agents.AgentVersionCapabilities x WHERE x.AgentVersionId IN (SELECT Id FROM #AV);

IF @Apply = 1 BEGIN DELETE x FROM agents.AgentVersionTools x WHERE x.AgentVersionId IN (SELECT Id FROM #AV) OR x.ToolVersionId IN (SELECT Id FROM #TV); INSERT #Report (Tbl, [Rows]) VALUES (N'agents.AgentVersionTools', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'agents.AgentVersionTools', COUNT_BIG(*) FROM agents.AgentVersionTools x WHERE x.AgentVersionId IN (SELECT Id FROM #AV) OR x.ToolVersionId IN (SELECT Id FROM #TV);

IF @Apply = 1 BEGIN DELETE x FROM agents.AgentTemplateTools x WHERE x.AgentId IN (SELECT AgentId FROM #Ag) OR x.ToolId IN (SELECT ToolId FROM #Tl); INSERT #Report (Tbl, [Rows]) VALUES (N'agents.AgentTemplateTools', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'agents.AgentTemplateTools', COUNT_BIG(*) FROM agents.AgentTemplateTools x WHERE x.AgentId IN (SELECT AgentId FROM #Ag) OR x.ToolId IN (SELECT ToolId FROM #Tl);

IF @Apply = 1 BEGIN DELETE x FROM agents.AgentVersions x WHERE x.AgentVersionId IN (SELECT Id FROM #AV); INSERT #Report (Tbl, [Rows]) VALUES (N'agents.AgentVersions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'agents.AgentVersions', COUNT_BIG(*) FROM agents.AgentVersions x WHERE x.AgentVersionId IN (SELECT Id FROM #AV);

IF @Apply = 1 BEGIN DELETE x FROM agents.ToolVersions x WHERE x.ToolVersionId IN (SELECT Id FROM #TV); INSERT #Report (Tbl, [Rows]) VALUES (N'agents.ToolVersions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'agents.ToolVersions', COUNT_BIG(*) FROM agents.ToolVersions x WHERE x.ToolVersionId IN (SELECT Id FROM #TV);

IF @Apply = 1 BEGIN DELETE x FROM agents.Agents x WHERE x.TenantId = @TenantId AND x.AgentId IN (SELECT AgentId FROM #Ag); INSERT #Report (Tbl, [Rows], Sample) VALUES (N'agents.Agents', @@ROWCOUNT, (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Ag ORDER BY Name) n)); END
ELSE INSERT #Report (Tbl, [Rows], Sample) SELECT N'agents.Agents', COUNT_BIG(*), (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Ag ORDER BY Name) n) FROM agents.Agents x WHERE x.TenantId = @TenantId AND x.AgentId IN (SELECT AgentId FROM #Ag);

IF @Apply = 1 BEGIN DELETE x FROM agents.Tools x WHERE x.TenantId = @TenantId AND x.ToolId IN (SELECT ToolId FROM #Tl); INSERT #Report (Tbl, [Rows], Sample) VALUES (N'agents.Tools', @@ROWCOUNT, (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Tl ORDER BY Name) n)); END
ELSE INSERT #Report (Tbl, [Rows], Sample) SELECT N'agents.Tools', COUNT_BIG(*), (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Tl ORDER BY Name) n) FROM agents.Tools x WHERE x.TenantId = @TenantId AND x.ToolId IN (SELECT ToolId FROM #Tl);

-- 5b. Workflow side: chat messages and shares, chat sessions, comments (one statement removes parent and child comments together), layouts, trigger fires and triggers,
--     promotion history and promotions, credential scope declarations, versions, definitions.
IF @Apply = 1 BEGIN DELETE x FROM studio.ChatMessages x WHERE x.SessionId IN (SELECT Id FROM #Cs); INSERT #Report (Tbl, [Rows]) VALUES (N'studio.ChatMessages', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'studio.ChatMessages', COUNT_BIG(*) FROM studio.ChatMessages x WHERE x.SessionId IN (SELECT Id FROM #Cs);

IF @Apply = 1 BEGIN DELETE x FROM studio.ChatSessionShares x WHERE x.SessionId IN (SELECT Id FROM #Cs); INSERT #Report (Tbl, [Rows]) VALUES (N'studio.ChatSessionShares', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'studio.ChatSessionShares', COUNT_BIG(*) FROM studio.ChatSessionShares x WHERE x.SessionId IN (SELECT Id FROM #Cs);

IF @Apply = 1 BEGIN DELETE x FROM studio.ChatSessions x WHERE x.SessionId IN (SELECT Id FROM #Cs); INSERT #Report (Tbl, [Rows]) VALUES (N'studio.ChatSessions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'studio.ChatSessions', COUNT_BIG(*) FROM studio.ChatSessions x WHERE x.SessionId IN (SELECT Id FROM #Cs);

IF @Apply = 1 BEGIN DELETE x FROM studio.WorkflowComments x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf); INSERT #Report (Tbl, [Rows]) VALUES (N'studio.WorkflowComments', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'studio.WorkflowComments', COUNT_BIG(*) FROM studio.WorkflowComments x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf);

IF @Apply = 1 BEGIN DELETE x FROM studio.WorkflowLayouts x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf); INSERT #Report (Tbl, [Rows]) VALUES (N'studio.WorkflowLayouts', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'studio.WorkflowLayouts', COUNT_BIG(*) FROM studio.WorkflowLayouts x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf);

IF @Apply = 1 BEGIN DELETE x FROM registry.TriggerFireLog x WHERE x.TriggerId IN (SELECT Id FROM #Tg); INSERT #Report (Tbl, [Rows]) VALUES (N'registry.TriggerFireLog', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'registry.TriggerFireLog', COUNT_BIG(*) FROM registry.TriggerFireLog x WHERE x.TriggerId IN (SELECT Id FROM #Tg);

IF @Apply = 1 BEGIN DELETE x FROM registry.Triggers x WHERE x.TriggerId IN (SELECT Id FROM #Tg); INSERT #Report (Tbl, [Rows]) VALUES (N'registry.Triggers', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'registry.Triggers', COUNT_BIG(*) FROM registry.Triggers x WHERE x.TriggerId IN (SELECT Id FROM #Tg);

IF @Apply = 1 BEGIN DELETE x FROM registry.PromotionHistory x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf); INSERT #Report (Tbl, [Rows]) VALUES (N'registry.PromotionHistory', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'registry.PromotionHistory', COUNT_BIG(*) FROM registry.PromotionHistory x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf);

IF @Apply = 1 BEGIN DELETE x FROM registry.WorkflowPromotions x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf); INSERT #Report (Tbl, [Rows]) VALUES (N'registry.WorkflowPromotions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'registry.WorkflowPromotions', COUNT_BIG(*) FROM registry.WorkflowPromotions x WHERE x.WorkflowId IN (SELECT WorkflowId FROM #Wf);

IF @Apply = 1 BEGIN DELETE x FROM registry.CredentialScopeDeclarations x WHERE x.WorkflowVersionId IN (SELECT Id FROM #WV); INSERT #Report (Tbl, [Rows]) VALUES (N'registry.CredentialScopeDeclarations', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'registry.CredentialScopeDeclarations', COUNT_BIG(*) FROM registry.CredentialScopeDeclarations x WHERE x.WorkflowVersionId IN (SELECT Id FROM #WV);

IF @Apply = 1 BEGIN DELETE x FROM registry.WorkflowVersions x WHERE x.WorkflowVersionId IN (SELECT Id FROM #WV); INSERT #Report (Tbl, [Rows]) VALUES (N'registry.WorkflowVersions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'registry.WorkflowVersions', COUNT_BIG(*) FROM registry.WorkflowVersions x WHERE x.WorkflowVersionId IN (SELECT Id FROM #WV);

IF @Apply = 1 BEGIN DELETE x FROM registry.WorkflowDefinitions x WHERE x.TenantId = @TenantId AND x.WorkflowId IN (SELECT WorkflowId FROM #Wf); INSERT #Report (Tbl, [Rows], Sample) VALUES (N'registry.WorkflowDefinitions', @@ROWCOUNT, (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Wf ORDER BY Name) n)); END
ELSE INSERT #Report (Tbl, [Rows], Sample) SELECT N'registry.WorkflowDefinitions', COUNT_BIG(*), (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Wf ORDER BY Name) n) FROM registry.WorkflowDefinitions x WHERE x.TenantId = @TenantId AND x.WorkflowId IN (SELECT WorkflowId FROM #Wf);

-- 5c. Connector side: tests, submissions, contributors, query-test payloads, introspection jobs, spec import jobs, link operations; null the link's approved revision
--     (a cycle: the link names its approved revision, the revision names its link); link revisions, links; connection details; null the connection's active revision
--     (a cycle with its revisions) and the owner connection of the doomed definitions (a cycle with their connection); revisions, connections, definition versions, definitions.
IF @Apply = 1 BEGIN DELETE x FROM connectors.ConnectionTests x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ConnectionTests', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ConnectionTests', COUNT_BIG(*) FROM connectors.ConnectionTests x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn);

-- build-simple-approvals (migration 0085): the tie rows of a submission to its first project link go first (they refer to both the submission and the link revision).
IF @Apply = 1 BEGIN DELETE x FROM connectors.ConnectionSubmissionLinks x WHERE x.TenantId = @TenantId AND (x.RevisionId IN (SELECT Id FROM #LR) OR x.SubmissionId IN (SELECT s.SubmissionId FROM connectors.ConnectionSubmissions s WHERE s.TenantId = @TenantId AND (s.ConnectionId IN (SELECT ConnectionId FROM #Cn) OR s.DefinitionVersionId IN (SELECT Id FROM #DV)))); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ConnectionSubmissionLinks', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ConnectionSubmissionLinks', COUNT_BIG(*) FROM connectors.ConnectionSubmissionLinks x WHERE x.TenantId = @TenantId AND (x.RevisionId IN (SELECT Id FROM #LR) OR x.SubmissionId IN (SELECT s.SubmissionId FROM connectors.ConnectionSubmissions s WHERE s.TenantId = @TenantId AND (s.ConnectionId IN (SELECT ConnectionId FROM #Cn) OR s.DefinitionVersionId IN (SELECT Id FROM #DV))));
IF @Apply = 1 BEGIN DELETE x FROM connectors.ConnectionSubmissions x WHERE x.TenantId = @TenantId AND (x.ConnectionId IN (SELECT ConnectionId FROM #Cn) OR x.DefinitionVersionId IN (SELECT Id FROM #DV)); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ConnectionSubmissions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ConnectionSubmissions', COUNT_BIG(*) FROM connectors.ConnectionSubmissions x WHERE x.TenantId = @TenantId AND (x.ConnectionId IN (SELECT ConnectionId FROM #Cn) OR x.DefinitionVersionId IN (SELECT Id FROM #DV));

IF @Apply = 1 BEGIN DELETE x FROM connectors.ConnectionDraftContributors x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ConnectionDraftContributors', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ConnectionDraftContributors', COUNT_BIG(*) FROM connectors.ConnectionDraftContributors x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn);

IF @Apply = 1 BEGIN DELETE x FROM connectors.DefinitionDraftContributors x WHERE x.TenantId = @TenantId AND x.DefinitionVersionId IN (SELECT Id FROM #DV); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.DefinitionDraftContributors', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.DefinitionDraftContributors', COUNT_BIG(*) FROM connectors.DefinitionDraftContributors x WHERE x.TenantId = @TenantId AND x.DefinitionVersionId IN (SELECT Id FROM #DV);

IF @Apply = 1 BEGIN DELETE x FROM connectors.RelationalQueryTestPayloads x WHERE x.TenantId = @TenantId AND x.JobId IN (SELECT Id FROM #Jb); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.RelationalQueryTestPayloads', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.RelationalQueryTestPayloads', COUNT_BIG(*) FROM connectors.RelationalQueryTestPayloads x WHERE x.TenantId = @TenantId AND x.JobId IN (SELECT Id FROM #Jb);

IF @Apply = 1 BEGIN DELETE x FROM connectors.RelationalIntrospectionJobs x WHERE x.TenantId = @TenantId AND x.JobId IN (SELECT Id FROM #Jb); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.RelationalIntrospectionJobs', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.RelationalIntrospectionJobs', COUNT_BIG(*) FROM connectors.RelationalIntrospectionJobs x WHERE x.TenantId = @TenantId AND x.JobId IN (SELECT Id FROM #Jb);

IF @Apply = 1 BEGIN DELETE x FROM connectors.SpecImportJobs x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.SpecImportJobs', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.SpecImportJobs', COUNT_BIG(*) FROM connectors.SpecImportJobs x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn);

IF @Apply = 1 BEGIN DELETE x FROM connectors.ProjectConnectionLinkOperations x WHERE x.TenantId = @TenantId AND x.RevisionId IN (SELECT Id FROM #LR); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ProjectConnectionLinkOperations', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ProjectConnectionLinkOperations', COUNT_BIG(*) FROM connectors.ProjectConnectionLinkOperations x WHERE x.TenantId = @TenantId AND x.RevisionId IN (SELECT Id FROM #LR);

IF @Apply = 1 BEGIN UPDATE x SET ApprovedRevisionId = NULL FROM connectors.ProjectConnectionLinks x WHERE x.TenantId = @TenantId AND x.LinkId IN (SELECT Id FROM #Lk) AND x.ApprovedRevisionId IS NOT NULL; INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ProjectConnectionLinks (ApprovedRevisionId set NULL)', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ProjectConnectionLinks (ApprovedRevisionId set NULL)', COUNT_BIG(*) FROM connectors.ProjectConnectionLinks x WHERE x.TenantId = @TenantId AND x.LinkId IN (SELECT Id FROM #Lk) AND x.ApprovedRevisionId IS NOT NULL;

IF @Apply = 1 BEGIN DELETE x FROM connectors.ProjectConnectionLinkRevisions x WHERE x.TenantId = @TenantId AND x.RevisionId IN (SELECT Id FROM #LR); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ProjectConnectionLinkRevisions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ProjectConnectionLinkRevisions', COUNT_BIG(*) FROM connectors.ProjectConnectionLinkRevisions x WHERE x.TenantId = @TenantId AND x.RevisionId IN (SELECT Id FROM #LR);

IF @Apply = 1 BEGIN DELETE x FROM connectors.ProjectConnectionLinks x WHERE x.TenantId = @TenantId AND x.LinkId IN (SELECT Id FROM #Lk); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ProjectConnectionLinks', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ProjectConnectionLinks', COUNT_BIG(*) FROM connectors.ProjectConnectionLinks x WHERE x.TenantId = @TenantId AND x.LinkId IN (SELECT Id FROM #Lk);

IF @Apply = 1 BEGIN DELETE x FROM connectors.MailboxConnectionDetails x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.MailboxConnectionDetails', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.MailboxConnectionDetails', COUNT_BIG(*) FROM connectors.MailboxConnectionDetails x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn);

IF @Apply = 1 BEGIN DELETE x FROM connectors.RelationalConnectionDetails x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.RelationalConnectionDetails', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.RelationalConnectionDetails', COUNT_BIG(*) FROM connectors.RelationalConnectionDetails x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn);

IF @Apply = 1 BEGIN UPDATE x SET ActiveRevisionId = NULL FROM connectors.Connections x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn) AND x.ActiveRevisionId IS NOT NULL; INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.Connections (ActiveRevisionId set NULL)', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.Connections (ActiveRevisionId set NULL)', COUNT_BIG(*) FROM connectors.Connections x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn) AND x.ActiveRevisionId IS NOT NULL;

IF @Apply = 1 BEGIN UPDATE x SET OwnerConnectionId = NULL FROM connectors.ConnectorDefinitions x WHERE x.TenantId = @TenantId AND x.DefinitionId IN (SELECT DefinitionId FROM #Df) AND x.OwnerConnectionId IS NOT NULL; INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ConnectorDefinitions (OwnerConnectionId set NULL)', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ConnectorDefinitions (OwnerConnectionId set NULL)', COUNT_BIG(*) FROM connectors.ConnectorDefinitions x WHERE x.TenantId = @TenantId AND x.DefinitionId IN (SELECT DefinitionId FROM #Df) AND x.OwnerConnectionId IS NOT NULL;

IF @Apply = 1 BEGIN DELETE x FROM connectors.ConnectionRevisions x WHERE x.TenantId = @TenantId AND x.RevisionId IN (SELECT Id FROM #CR); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ConnectionRevisions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ConnectionRevisions', COUNT_BIG(*) FROM connectors.ConnectionRevisions x WHERE x.TenantId = @TenantId AND x.RevisionId IN (SELECT Id FROM #CR);

IF @Apply = 1 BEGIN DELETE x FROM connectors.Connections x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn); INSERT #Report (Tbl, [Rows], Sample) VALUES (N'connectors.Connections', @@ROWCOUNT, (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Cn ORDER BY Name) n)); END
ELSE INSERT #Report (Tbl, [Rows], Sample) SELECT N'connectors.Connections', COUNT_BIG(*), (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Cn ORDER BY Name) n) FROM connectors.Connections x WHERE x.TenantId = @TenantId AND x.ConnectionId IN (SELECT ConnectionId FROM #Cn);

IF @Apply = 1 BEGIN DELETE x FROM connectors.ConnectorDefinitionVersions x WHERE x.TenantId = @TenantId AND x.DefinitionVersionId IN (SELECT Id FROM #DV); INSERT #Report (Tbl, [Rows]) VALUES (N'connectors.ConnectorDefinitionVersions', @@ROWCOUNT); END
ELSE INSERT #Report (Tbl, [Rows]) SELECT N'connectors.ConnectorDefinitionVersions', COUNT_BIG(*) FROM connectors.ConnectorDefinitionVersions x WHERE x.TenantId = @TenantId AND x.DefinitionVersionId IN (SELECT Id FROM #DV);

IF @Apply = 1 BEGIN DELETE x FROM connectors.ConnectorDefinitions x WHERE x.TenantId = @TenantId AND x.DefinitionId IN (SELECT DefinitionId FROM #Df); INSERT #Report (Tbl, [Rows], Sample) VALUES (N'connectors.ConnectorDefinitions', @@ROWCOUNT, (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Df ORDER BY Name) n)); END
ELSE INSERT #Report (Tbl, [Rows], Sample) SELECT N'connectors.ConnectorDefinitions', COUNT_BIG(*), (SELECT STRING_AGG(n.Name, N', ') FROM (SELECT TOP (3) Name FROM #Df ORDER BY Name) n) FROM connectors.ConnectorDefinitions x WHERE x.TenantId = @TenantId AND x.DefinitionId IN (SELECT DefinitionId FROM #Df);

-- 6. Re-enable the guards (apply only) ----------------------------------------------------------------------------------------------------------------------------
-- Steps: ENABLE TRIGGER for the same eleven triggers, still inside the caller's transaction; the caller commits (or rolls back, which also restores them).
IF @Apply = 1
BEGIN
    ENABLE TRIGGER agents.TR_AgentVersions_PublishedNotDeletable ON agents.AgentVersions;
    ENABLE TRIGGER agents.TR_AgentVersionTools_Guard ON agents.AgentVersionTools;
    ENABLE TRIGGER agents.TR_AgentVersionCapabilities_Guard ON agents.AgentVersionCapabilities;
    ENABLE TRIGGER agents.TR_ToolVersions_PublishedNotDeletable ON agents.ToolVersions;
    ENABLE TRIGGER connectors.TR_ConnectionRevisions_NotDeletable ON connectors.ConnectionRevisions;
    ENABLE TRIGGER connectors.TR_ConnectorDefinitionVersions_NotDeletable ON connectors.ConnectorDefinitionVersions;
    ENABLE TRIGGER connectors.TR_RelationalConnectionDetails_NotDeletable ON connectors.RelationalConnectionDetails;
    ENABLE TRIGGER connectors.TR_Connections_Guard ON connectors.Connections;
    ENABLE TRIGGER connectors.TR_ConnectorDefinitions_IdentityImmutable ON connectors.ConnectorDefinitions;
    ENABLE TRIGGER connectors.TR_ConnectorDefinitions_OwnerGuard ON connectors.ConnectorDefinitions;
    ENABLE TRIGGER connectors.TR_ProjectConnectionLinks_Guard ON connectors.ProjectConnectionLinks;
END;

SELECT Seq, Tbl, [Rows], Sample FROM #Report ORDER BY Seq;
SELECT Tbl, Id, Name, Reason FROM #Blocked ORDER BY Tbl, Name;
