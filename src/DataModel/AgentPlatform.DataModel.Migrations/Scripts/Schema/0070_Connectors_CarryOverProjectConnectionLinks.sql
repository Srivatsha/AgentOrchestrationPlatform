-- File: 0070_Connectors_CarryOverProjectConnectionLinks.sql
-- build-project-connections part A, work item A2 (owner, 2026-11-26; brief .claude/skills/build-project-connections/SKILL.md, section D3 as narrowed by D9 SE-P09, SE-P06/SE-P17 for
-- how the trigger is passed). DATA ONLY: it needs the tables of 0069 and creates no object. Numbered 0070 (take the next free number at merge, after 0069).
--
-- WHY. From this release a run may use a connection only through an approved link of its project (D4). Every project that uses a connection TODAY must keep working with no one
-- republishing anything, so this script writes one live link per piece of current usage evidence, with Origin = CarriedOver and one Approved revision (ChangeKind = CarriedOver,
-- DataScope = All, no requester and no decider), and points the link at it. A carried-over link delivers EXACTLY the credential the run gets today.
--
-- EVIDENCE (per tenant, for every connection that has an Active revision; archived connections included, so unarchiving keeps working). The key of a link is
-- (tenant, connection, project); the project is the workflow definition's ProjectId (NULL = workflows outside a project) or the intake's ProjectId.
--   1. Workflow pins. The versions read are every version of every non-deleted workflow definition (drafts included, so Studio work in progress keeps working) PLUS every version
--      referenced by a non-terminal execution.RunHistory row, even when its definition is deleted (SE-P09: a run paused across the change resumes against its link). In each
--      graph an agent.invoke node's pinned agent version, then that version's pinned tool versions (agents.AgentVersionTools) with a ConnectionId, and a tool.run node's pinned
--      tool version with a ConnectionId.
--      The stored graph is the canonical JSON of GraphDocumentJsonMapper.ToJson: { "StartNodeId": s, "Nodes": [ { "NodeId", "NodeType", "DisplayName",
--      "Properties": { "<name>": "<string value>" } } ], "Edges": [ ... ] }, property names PascalCase and written exactly so (System.Text.Json with no naming policy), the node type
--      key "NodeType" = "agent.invoke" / "tool.run", the pins "Properties.AgentVersionId" / "Properties.ToolVersionId" (string values: the registry stores whatever text the client
--      sent and accepts anything Guid.TryParse accepts, so the text is normalised below: braces and parentheses stripped, the 32-digit form dashed). OPENJSON paths are
--      case-sensitive, which matches the registry's ordinal property lookup. A graph that is not valid JSON contributes nothing (it can never run).
--   2. Credential scope declarations (registry.CredentialScopeDeclarations of those same versions). SE-P09: a declaration creates a link ONLY when exactly one connection of the
--      tenant has an Active revision with that exact pair (case-insensitive) AND the graph read for that version found no connection with that pair. Otherwise nothing is
--      written and scripts/report-project-links.sql lists the row under "declaration only, not carried over".
--   3. Email intakes: every intake.Intakes row (any status): (its ProjectId, its ConnectionId).
--
-- THE LINK'S LOGIN. When the connection's Active revision has a credential pair, the link points to a Credential asset (assets.Assets, AssetTypeId 5) with exactly that pair: the oldest
-- TENANT-LEVEL one; else the oldest asset of the link's OWN project; else this script CREATES one tenant-level Credential asset named '<connection name> login' (cut to 200
-- characters, then ' (2)', ' (3)' on a name clash), shared by every link of that connection that needed it. The frozen pair of the revision is the connection revision's pair.
-- A connection without a pair gets a link with no login.
--
-- CREDENTIALKIND BACKFILL. UsernamePassword for every Credential asset whose pair is a security.TenantCredentialScopes row of its tenant (and whose kind is still NULL); others stay
-- NULL.
--
-- NO AUDIT ROWS. audit.AuditEvents is hash-chained and written only through IAuditWriter, so this script writes none; Origin = CarriedOver is the record (docs/implementation-log.md
-- says so), and scripts/report-project-links.sql lists the result for the owner.
--
-- SE-P06 / SE-P17. The revision INSERT trigger refuses anything but a Pending request with a requester, and no host principal can pass it. This script runs
-- DISABLE TRIGGER before its inserts and ENABLE TRIGGER after them, inside ONE transaction (XACT_ABORT ON: an error rolls back the inserts and the trigger state together, so the
-- trigger can never be left disabled). It needs ALTER on the table, which app_role and the Runner and Broker principals lack; migrations run before the hosts start.
--
-- IDEMPOTENT. A candidate whose key already has a live link of any origin, or any CarriedOver link even a removed one (the owner removed it on purpose), is skipped, so running the
-- script again adds nothing and never resurrects a removed link. Assets are created only for candidates that are actually inserted. The backfill only touches NULL kinds.
-- REVERSE (manual): delete the Origin = 'CarriedOver' links with their revisions (clear ApprovedRevisionId first), and the '<name> login' assets created here that no link uses.

SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
SET NOCOUNT ON;
GO

IF OBJECT_ID(N'connectors.ProjectConnectionLinks', N'U') IS NULL OR OBJECT_ID(N'connectors.ProjectConnectionLinkRevisions', N'U') IS NULL
    THROW 50540, 'Migration 0070 needs the tables created by 0069 (connectors.ProjectConnectionLinks and ProjectConnectionLinkRevisions).', 1;
GO

BEGIN TRANSACTION;

-- ------------------------------------------------------------------------------------------------------------------
-- 1. The versions in scope: non-deleted definitions' versions, plus versions a non-terminal run references.
-- ------------------------------------------------------------------------------------------------------------------
CREATE TABLE #Scope (WorkflowVersionId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, ProjectId UNIQUEIDENTIFIER NULL);

INSERT INTO #Scope (WorkflowVersionId, TenantId, ProjectId)
SELECT v.WorkflowVersionId, d.TenantId, d.ProjectId
FROM registry.WorkflowVersions v
INNER JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId
WHERE d.DeletedAt IS NULL
   OR EXISTS (SELECT 1
              FROM execution.RunHistory r
              INNER JOIN ref.RunStatusCodes s ON s.StatusCode = r.Status AND s.IsTerminal = 0
              WHERE r.WorkflowVersionId = v.WorkflowVersionId);

-- ------------------------------------------------------------------------------------------------------------------
-- 2. The connections that have an Active revision, with that revision's pair.
-- ------------------------------------------------------------------------------------------------------------------
CREATE TABLE #ConnPair (ConnectionId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, ConnectionName NVARCHAR(200) NOT NULL,
                        TargetType NVARCHAR(100) NULL, ScopeName NVARCHAR(200) NULL);

INSERT INTO #ConnPair (ConnectionId, TenantId, ConnectionName, TargetType, ScopeName)
SELECT c.ConnectionId, c.TenantId, c.Name, r.CredentialTargetType, r.CredentialScopeName
FROM connectors.Connections c
INNER JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.Status = N'Active';

-- ------------------------------------------------------------------------------------------------------------------
-- 3. Evidence 1: read every agent.invoke and tool.run node of the in-scope graphs (the LIKE prefilter keeps the JSON parse to graphs that can contain them).
-- ------------------------------------------------------------------------------------------------------------------
CREATE TABLE #Nodes (WorkflowVersionId UNIQUEIDENTIFIER NOT NULL, NodeType NVARCHAR(100) NOT NULL, AgentVersionText NVARCHAR(100) NULL, ToolVersionText NVARCHAR(100) NULL);

INSERT INTO #Nodes (WorkflowVersionId, NodeType, AgentVersionText, ToolVersionText)
SELECT s.WorkflowVersionId, n.NodeType, n.AgentVersionText, n.ToolVersionText
FROM #Scope s
INNER JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = s.WorkflowVersionId
CROSS APPLY OPENJSON(CASE WHEN ISJSON(v.GraphDocument) = 1 THEN v.GraphDocument ELSE N'{}' END, N'$.Nodes')
    WITH (NodeType NVARCHAR(100) N'$.NodeType',
          AgentVersionText NVARCHAR(100) N'$.Properties.AgentVersionId',
          ToolVersionText NVARCHAR(100) N'$.Properties.ToolVersionId') n
WHERE (v.GraphDocument LIKE N'%agent.invoke%' OR v.GraphDocument LIKE N'%tool.run%')
  AND n.NodeType IN (N'agent.invoke', N'tool.run');

-- Normalise the pin text the way Guid.TryParse accepts it: braces and parentheses stripped, the 32-digit form dashed.
CREATE TABLE #Pins (WorkflowVersionId UNIQUEIDENTIFIER NOT NULL, NodeType NVARCHAR(100) NOT NULL, PinId UNIQUEIDENTIFIER NOT NULL);

INSERT INTO #Pins (WorkflowVersionId, NodeType, PinId)
SELECT x.WorkflowVersionId, x.NodeType, TRY_CONVERT(UNIQUEIDENTIFIER, x.Dashed)
FROM (
    SELECT n.WorkflowVersionId, n.NodeType,
           CASE WHEN LEN(t.Stripped) = 32 AND t.Stripped NOT LIKE N'%[^0-9A-Fa-f]%'
                THEN STUFF(STUFF(STUFF(STUFF(t.Stripped, 21, 0, N'-'), 17, 0, N'-'), 13, 0, N'-'), 9, 0, N'-')
                ELSE t.Stripped END AS Dashed
    FROM #Nodes n
    CROSS APPLY (SELECT CASE WHEN n.NodeType = N'agent.invoke' THEN n.AgentVersionText ELSE n.ToolVersionText END AS Raw) r
    CROSS APPLY (SELECT REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(r.Raw)), N'{', N''), N'}', N''), N'(', N''), N')', N'') AS Stripped) t
) x
WHERE TRY_CONVERT(UNIQUEIDENTIFIER, x.Dashed) IS NOT NULL;

-- (workflow version, connection) pairs the graphs use: through an agent version's pinned tool versions, or a tool.run node's own tool version.
CREATE TABLE #Used (WorkflowVersionId UNIQUEIDENTIFIER NOT NULL, ConnectionId UNIQUEIDENTIFIER NOT NULL, PRIMARY KEY (WorkflowVersionId, ConnectionId));

INSERT INTO #Used (WorkflowVersionId, ConnectionId)
SELECT p.WorkflowVersionId, tv.ConnectionId
FROM #Pins p
INNER JOIN agents.AgentVersionTools avt ON avt.AgentVersionId = p.PinId
INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId AND tv.ConnectionId IS NOT NULL
WHERE p.NodeType = N'agent.invoke'
UNION
SELECT p.WorkflowVersionId, tv.ConnectionId
FROM #Pins p
INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = p.PinId AND tv.ConnectionId IS NOT NULL
WHERE p.NodeType = N'tool.run';

-- ------------------------------------------------------------------------------------------------------------------
-- 4. The candidate links: (tenant, connection, project), distinct across the three kinds of evidence.
-- ------------------------------------------------------------------------------------------------------------------
CREATE TABLE #Cand (CandId INT IDENTITY(1, 1) NOT NULL PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, ConnectionId UNIQUEIDENTIFIER NOT NULL, ProjectId UNIQUEIDENTIFIER NULL,
                    LinkId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID(), RevisionId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID(),
                    TargetType NVARCHAR(100) NULL, ScopeName NVARCHAR(200) NULL, AssetId UNIQUEIDENTIFIER NULL);

INSERT INTO #Cand (TenantId, ConnectionId, ProjectId)
SELECT TenantId, ConnectionId, ProjectId
FROM (
    -- 1. workflow pins
    SELECT s.TenantId, cp.ConnectionId, s.ProjectId
    FROM #Used u
    INNER JOIN #Scope s ON s.WorkflowVersionId = u.WorkflowVersionId
    INNER JOIN #ConnPair cp ON cp.ConnectionId = u.ConnectionId AND cp.TenantId = s.TenantId
    UNION
    -- 2. declarations (SE-P09: exactly one connection has the pair, and the graph read of that version found no connection with that pair)
    SELECT s.TenantId, cp.ConnectionId, s.ProjectId
    FROM registry.CredentialScopeDeclarations d
    INNER JOIN #Scope s ON s.WorkflowVersionId = d.WorkflowVersionId
    INNER JOIN #ConnPair cp ON cp.TenantId = s.TenantId
        AND cp.TargetType COLLATE Latin1_General_CI_AS = d.TargetType COLLATE Latin1_General_CI_AS
        AND cp.ScopeName COLLATE Latin1_General_CI_AS = d.ScopeName COLLATE Latin1_General_CI_AS
    WHERE (SELECT COUNT(*) FROM #ConnPair x
           WHERE x.TenantId = s.TenantId
             AND x.TargetType COLLATE Latin1_General_CI_AS = d.TargetType COLLATE Latin1_General_CI_AS
             AND x.ScopeName COLLATE Latin1_General_CI_AS = d.ScopeName COLLATE Latin1_General_CI_AS) = 1
      AND NOT EXISTS (SELECT 1
                      FROM #Used u
                      INNER JOIN #ConnPair uc ON uc.ConnectionId = u.ConnectionId AND uc.TenantId = s.TenantId
                      WHERE u.WorkflowVersionId = d.WorkflowVersionId
                        AND uc.TargetType COLLATE Latin1_General_CI_AS = d.TargetType COLLATE Latin1_General_CI_AS
                        AND uc.ScopeName COLLATE Latin1_General_CI_AS = d.ScopeName COLLATE Latin1_General_CI_AS)
    UNION
    -- 3. email intakes (any status)
    SELECT i.TenantId, cp.ConnectionId, i.ProjectId
    FROM intake.Intakes i
    INNER JOIN #ConnPair cp ON cp.ConnectionId = i.ConnectionId AND cp.TenantId = i.TenantId
) e
WHERE (e.ProjectId IS NULL OR EXISTS (SELECT 1 FROM projects.Projects p WHERE p.ProjectId = e.ProjectId AND p.TenantId = e.TenantId))
  AND NOT EXISTS (SELECT 1
                  FROM connectors.ProjectConnectionLinks l
                  WHERE l.TenantId = e.TenantId AND l.ConnectionId = e.ConnectionId
                    AND (l.ProjectId = e.ProjectId OR (l.ProjectId IS NULL AND e.ProjectId IS NULL))
                    AND (l.RemovedAt IS NULL OR l.Origin = N'CarriedOver'));

-- ------------------------------------------------------------------------------------------------------------------
-- 5. The login of each candidate, resolved against the state BEFORE this script creates anything.
-- ------------------------------------------------------------------------------------------------------------------
UPDATE c SET TargetType = cp.TargetType, ScopeName = cp.ScopeName
FROM #Cand c
INNER JOIN #ConnPair cp ON cp.ConnectionId = c.ConnectionId
WHERE cp.ScopeName IS NOT NULL AND cp.TargetType IS NOT NULL;

UPDATE c SET AssetId = COALESCE(
    (SELECT TOP (1) a.AssetId FROM assets.Assets a
     WHERE a.TenantId = c.TenantId AND a.AssetTypeId = 5 AND a.ProjectId IS NULL
       AND a.CredentialTargetType COLLATE Latin1_General_CI_AS = c.TargetType COLLATE Latin1_General_CI_AS
       AND a.CredentialScopeName COLLATE Latin1_General_CI_AS = c.ScopeName COLLATE Latin1_General_CI_AS
     ORDER BY a.CreatedAt, a.AssetId),
    (SELECT TOP (1) a.AssetId FROM assets.Assets a
     WHERE a.TenantId = c.TenantId AND a.AssetTypeId = 5 AND c.ProjectId IS NOT NULL AND a.ProjectId = c.ProjectId
       AND a.CredentialTargetType COLLATE Latin1_General_CI_AS = c.TargetType COLLATE Latin1_General_CI_AS
       AND a.CredentialScopeName COLLATE Latin1_General_CI_AS = c.ScopeName COLLATE Latin1_General_CI_AS
     ORDER BY a.CreatedAt, a.AssetId))
FROM #Cand c
WHERE c.ScopeName IS NOT NULL;

-- Connections that still need a login: create ONE tenant-level Credential asset per connection, named '<connection name> login' (then ' (2)', ' (3)' on a clash).
CREATE TABLE #NeedAsset (ConnectionId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, ConnectionName NVARCHAR(200) NOT NULL,
                         TargetType NVARCHAR(100) NOT NULL, ScopeName NVARCHAR(200) NOT NULL, NewAssetId UNIQUEIDENTIFIER NOT NULL DEFAULT NEWID());

INSERT INTO #NeedAsset (ConnectionId, TenantId, ConnectionName, TargetType, ScopeName)
SELECT DISTINCT c.ConnectionId, c.TenantId, cp.ConnectionName, c.TargetType, c.ScopeName
FROM #Cand c
INNER JOIN #ConnPair cp ON cp.ConnectionId = c.ConnectionId
WHERE c.ScopeName IS NOT NULL AND c.AssetId IS NULL;

DECLARE @ConnectionId UNIQUEIDENTIFIER, @TenantId UNIQUEIDENTIFIER, @ConnectionName NVARCHAR(200), @TargetType NVARCHAR(100), @ScopeName NVARCHAR(200), @NewAssetId UNIQUEIDENTIFIER;
DECLARE @Base NVARCHAR(200), @Name NVARCHAR(200), @Suffix NVARCHAR(10), @N INT;

DECLARE need_cursor CURSOR LOCAL FAST_FORWARD FOR
    SELECT ConnectionId, TenantId, ConnectionName, TargetType, ScopeName, NewAssetId FROM #NeedAsset ORDER BY ConnectionName, ConnectionId;
OPEN need_cursor;
FETCH NEXT FROM need_cursor INTO @ConnectionId, @TenantId, @ConnectionName, @TargetType, @ScopeName, @NewAssetId;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @Base = LEFT(@ConnectionName + N' login', 200);
    SET @Name = @Base;
    SET @N = 1;
    WHILE EXISTS (SELECT 1 FROM assets.Assets a WHERE a.TenantId = @TenantId AND a.ProjectId IS NULL AND a.Name = @Name)
    BEGIN
        SET @N = @N + 1;
        SET @Suffix = N' (' + CONVERT(NVARCHAR(10), @N) + N')';
        SET @Name = LEFT(@Base, 200 - LEN(@Suffix)) + @Suffix;
    END

    INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName)
    VALUES (@NewAssetId, @TenantId, NULL, @Name, 5, @TargetType, @ScopeName);

    FETCH NEXT FROM need_cursor INTO @ConnectionId, @TenantId, @ConnectionName, @TargetType, @ScopeName, @NewAssetId;
END
CLOSE need_cursor;
DEALLOCATE need_cursor;

UPDATE c SET AssetId = na.NewAssetId
FROM #Cand c
INNER JOIN #NeedAsset na ON na.ConnectionId = c.ConnectionId
WHERE c.AssetId IS NULL AND c.ScopeName IS NOT NULL;

-- ------------------------------------------------------------------------------------------------------------------
-- 6. The inserts. The revision INSERT trigger (SE-P06) is disabled for these statements only and enabled again before the pointer update; one transaction, XACT_ABORT ON.
-- ------------------------------------------------------------------------------------------------------------------
ALTER TABLE connectors.ProjectConnectionLinkRevisions DISABLE TRIGGER TR_ProjectConnectionLinkRevisions_InsertGuard;

INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, ApprovedRevisionId, Origin, CreatedBy, CreatedAt)
SELECT LinkId, TenantId, ConnectionId, ProjectId, NULL, N'CarriedOver', NULL, SYSUTCDATETIME()
FROM #Cand;

INSERT INTO connectors.ProjectConnectionLinkRevisions
    (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, [Status], CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy, RequestedAt, DecidedBy, DecidedAt, DecisionComment)
SELECT RevisionId, LinkId, TenantId, 1, N'CarriedOver', N'Approved', AssetId, CASE WHEN AssetId IS NULL THEN NULL ELSE TargetType END, CASE WHEN AssetId IS NULL THEN NULL ELSE ScopeName END,
       N'All', NULL, SYSUTCDATETIME(), NULL, SYSUTCDATETIME(), NULL
FROM #Cand;

ALTER TABLE connectors.ProjectConnectionLinkRevisions ENABLE TRIGGER TR_ProjectConnectionLinkRevisions_InsertGuard;

UPDATE l SET ApprovedRevisionId = c.RevisionId
FROM connectors.ProjectConnectionLinks l
INNER JOIN #Cand c ON c.LinkId = l.LinkId;

-- ------------------------------------------------------------------------------------------------------------------
-- 7. CredentialKind backfill (also covers the assets created above).
-- ------------------------------------------------------------------------------------------------------------------
UPDATE a SET CredentialKind = N'UsernamePassword'
FROM assets.Assets a
WHERE a.AssetTypeId = 5 AND a.CredentialKind IS NULL
  AND EXISTS (SELECT 1 FROM security.TenantCredentialScopes t
              WHERE t.TenantId = a.TenantId
                AND t.TargetType COLLATE Latin1_General_CI_AS = a.CredentialTargetType COLLATE Latin1_General_CI_AS
                AND t.ScopeName COLLATE Latin1_General_CI_AS = a.CredentialScopeName COLLATE Latin1_General_CI_AS);

DECLARE @Links INT = (SELECT COUNT(*) FROM #Cand);
DECLARE @Assets INT = (SELECT COUNT(*) FROM #NeedAsset);
PRINT CONCAT(N'0070: ', @Links, N' carried-over project link(s) created, ', @Assets, N' login asset(s) created.');

COMMIT TRANSACTION;

DROP TABLE #NeedAsset;
DROP TABLE #Cand;
DROP TABLE #Used;
DROP TABLE #Pins;
DROP TABLE #Nodes;
DROP TABLE #ConnPair;
DROP TABLE #Scope;
GO
