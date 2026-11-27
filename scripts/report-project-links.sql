-- File: report-project-links.sql
-- Read-only report for the owner after the project-connections change lands (build-project-connections A2, brief D3 and D9 SE-P09). It changes nothing in the database
-- (it uses session temporary tables only). Run it with, for example:
--     sqlcmd -S .\SRI -E -C -I -d <database> -i scripts\report-project-links.sql -W -w 300
-- (-I is needed: the project-link tables carry filtered indexes). Never pass a password; it prints names only, never a login value, vault path or secret name.
--
-- SECTIONS
--   1. Links per connection and project: origin, state, the login (Credential asset) name and kind label, the data scope and the operation count.
--   2. Carried-over links per connection (how many projects the migration linked to each connection).
--   3. Carried-over links that came ONLY from workflow drafts never promoted (no promoted/archived version, no run in flight, no intake, no declaration of a promoted version
--      supports them): the first ones to review and remove if not wanted.
--   4. Declaration only, not carried over (SE-P09): credential scope declarations of a workflow version whose graph names no connection with that pair, where the pair is shared by
--      several connections ("ambiguous") or by none ("no connection"). Nothing was linked for these; a project that really needs one requests it on the connection's Projects tab.
-- The evidence rules are the ones of migration 0070 (non-deleted definitions' versions plus versions a non-terminal run references; the graph shape is
-- Nodes[].NodeType / Properties.AgentVersionId / Properties.ToolVersionId).

SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

-- ---------------------------------------------------------------------------------------------------------------------
-- 1. Links per connection and project
-- ---------------------------------------------------------------------------------------------------------------------
SELECT t.Name AS Tenant,
       c.Name AS Connection,
       COALESCE(p.Name, N'(Workflows outside a project)') AS Project,
       l.Origin,
       CASE WHEN l.RemovedAt IS NOT NULL THEN N'Removed'
            WHEN l.ApprovedRevisionId IS NULL THEN N'Waiting for approval'
            WHEN EXISTS (SELECT 1 FROM connectors.ProjectConnectionLinkRevisions pr WHERE pr.LinkId = l.LinkId AND pr.[Status] = N'Pending') THEN N'Approved, change waiting'
            ELSE N'Approved' END AS [State],
       a.Name AS Login,
       CASE WHEN a.AssetId IS NULL THEN N'(no login)'
            WHEN a.CredentialKind = N'Microsoft365App' THEN N'Microsoft 365 app'
            WHEN a.CredentialKind = N'ApiCredential' THEN N'API credential'
            WHEN a.CredentialKind = N'UsernamePassword' AND a.CredentialTargetType = N'Relational' THEN N'SQL login'
            WHEN a.CredentialKind = N'UsernamePassword' AND a.CredentialTargetType = N'Browser' THEN N'Website login'
            WHEN a.CredentialKind = N'UsernamePassword' AND a.CredentialTargetType = N'Mailbox' THEN N'Mailbox login'
            ELSE N'Credential' END AS LoginKind,
       CASE WHEN a.AssetId IS NULL THEN N'' WHEN a.ProjectId IS NULL THEN N'shared' ELSE N'project' END AS LoginScope,
       r.DataScope,
       (SELECT COUNT(*) FROM connectors.ProjectConnectionLinkOperations o WHERE o.RevisionId = r.RevisionId) AS OperationCount,
       l.CreatedAt
FROM connectors.ProjectConnectionLinks l
INNER JOIN tenancy.Tenants t ON t.TenantId = l.TenantId
INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId
LEFT JOIN projects.Projects p ON p.ProjectId = l.ProjectId
LEFT JOIN connectors.ProjectConnectionLinkRevisions r ON r.RevisionId = l.ApprovedRevisionId
LEFT JOIN assets.Assets a ON a.AssetId = r.CredentialAssetId
ORDER BY t.Name, c.Name, Project;
GO

-- ---------------------------------------------------------------------------------------------------------------------
-- 2. Carried-over links per connection
-- ---------------------------------------------------------------------------------------------------------------------
SELECT t.Name AS Tenant, c.Name AS Connection, COUNT(*) AS CarriedOverLinks,
       SUM(CASE WHEN l.ProjectId IS NULL THEN 1 ELSE 0 END) AS OutsideAProject
FROM connectors.ProjectConnectionLinks l
INNER JOIN tenancy.Tenants t ON t.TenantId = l.TenantId
INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId
WHERE l.Origin = N'CarriedOver' AND l.RemovedAt IS NULL
GROUP BY t.Name, c.Name
ORDER BY t.Name, c.Name;
GO

-- ---------------------------------------------------------------------------------------------------------------------
-- Shared evidence (the same reads as migration 0070)
-- ---------------------------------------------------------------------------------------------------------------------
CREATE TABLE #Scope (WorkflowVersionId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, ProjectId UNIQUEIDENTIFIER NULL, VersionStatus NVARCHAR(20) NOT NULL,
                     InFlight BIT NOT NULL);

INSERT INTO #Scope (WorkflowVersionId, TenantId, ProjectId, VersionStatus, InFlight)
SELECT v.WorkflowVersionId, d.TenantId, d.ProjectId, v.[Status],
       CASE WHEN EXISTS (SELECT 1 FROM execution.RunHistory r INNER JOIN ref.RunStatusCodes s ON s.StatusCode = r.[Status] AND s.IsTerminal = 0 WHERE r.WorkflowVersionId = v.WorkflowVersionId)
            THEN 1 ELSE 0 END
FROM registry.WorkflowVersions v
INNER JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId
WHERE d.DeletedAt IS NULL
   OR EXISTS (SELECT 1 FROM execution.RunHistory r INNER JOIN ref.RunStatusCodes s ON s.StatusCode = r.[Status] AND s.IsTerminal = 0 WHERE r.WorkflowVersionId = v.WorkflowVersionId);

CREATE TABLE #ConnPair (ConnectionId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, TenantId UNIQUEIDENTIFIER NOT NULL, TargetType NVARCHAR(100) NULL, ScopeName NVARCHAR(200) NULL);

INSERT INTO #ConnPair (ConnectionId, TenantId, TargetType, ScopeName)
SELECT c.ConnectionId, c.TenantId, r.CredentialTargetType, r.CredentialScopeName
FROM connectors.Connections c
INNER JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.[Status] = N'Active';

CREATE TABLE #Pins (WorkflowVersionId UNIQUEIDENTIFIER NOT NULL, NodeType NVARCHAR(100) NOT NULL, PinId UNIQUEIDENTIFIER NOT NULL);

INSERT INTO #Pins (WorkflowVersionId, NodeType, PinId)
SELECT x.WorkflowVersionId, x.NodeType, TRY_CONVERT(UNIQUEIDENTIFIER, x.Dashed)
FROM (
    SELECT s.WorkflowVersionId, n.NodeType,
           CASE WHEN LEN(t.Stripped) = 32 AND t.Stripped NOT LIKE N'%[^0-9A-Fa-f]%'
                THEN STUFF(STUFF(STUFF(STUFF(t.Stripped, 21, 0, N'-'), 17, 0, N'-'), 13, 0, N'-'), 9, 0, N'-')
                ELSE t.Stripped END AS Dashed
    FROM #Scope s
    INNER JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = s.WorkflowVersionId
    CROSS APPLY OPENJSON(CASE WHEN ISJSON(v.GraphDocument) = 1 THEN v.GraphDocument ELSE N'{}' END, N'$.Nodes')
        WITH (NodeType NVARCHAR(100) N'$.NodeType', AgentVersionText NVARCHAR(100) N'$.Properties.AgentVersionId', ToolVersionText NVARCHAR(100) N'$.Properties.ToolVersionId') n
    CROSS APPLY (SELECT CASE WHEN n.NodeType = N'agent.invoke' THEN n.AgentVersionText ELSE n.ToolVersionText END AS Raw) r
    CROSS APPLY (SELECT REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(r.Raw)), N'{', N''), N'}', N''), N'(', N''), N')', N'') AS Stripped) t
    WHERE (v.GraphDocument LIKE N'%agent.invoke%' OR v.GraphDocument LIKE N'%tool.run%') AND n.NodeType IN (N'agent.invoke', N'tool.run')
) x
WHERE TRY_CONVERT(UNIQUEIDENTIFIER, x.Dashed) IS NOT NULL;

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
GO

-- ---------------------------------------------------------------------------------------------------------------------
-- 3. Carried-over links supported only by drafts never promoted
-- ---------------------------------------------------------------------------------------------------------------------
-- A link is "firm" when something other than an unpromoted draft supports it: a promoted or archived version, a version a run in flight references, an intake, or a declaration of such
-- a version. The graph evidence of a Draft version that no run references does not make it firm.
SELECT t.Name AS Tenant, c.Name AS Connection, COALESCE(p.Name, N'(Workflows outside a project)') AS Project, l.CreatedAt
FROM connectors.ProjectConnectionLinks l
INNER JOIN tenancy.Tenants t ON t.TenantId = l.TenantId
INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId
LEFT JOIN projects.Projects p ON p.ProjectId = l.ProjectId
WHERE l.Origin = N'CarriedOver' AND l.RemovedAt IS NULL
  AND NOT EXISTS (SELECT 1 FROM intake.Intakes i
                  WHERE i.TenantId = l.TenantId AND i.ConnectionId = l.ConnectionId AND (i.ProjectId = l.ProjectId OR (i.ProjectId IS NULL AND l.ProjectId IS NULL)))
  AND NOT EXISTS (SELECT 1 FROM #Used u INNER JOIN #Scope s ON s.WorkflowVersionId = u.WorkflowVersionId
                  WHERE u.ConnectionId = l.ConnectionId AND s.TenantId = l.TenantId AND (s.ProjectId = l.ProjectId OR (s.ProjectId IS NULL AND l.ProjectId IS NULL))
                    AND (s.VersionStatus <> N'Draft' OR s.InFlight = 1))
  AND NOT EXISTS (SELECT 1
                  FROM registry.CredentialScopeDeclarations d
                  INNER JOIN #Scope s ON s.WorkflowVersionId = d.WorkflowVersionId
                  INNER JOIN #ConnPair cp ON cp.ConnectionId = l.ConnectionId
                  WHERE s.TenantId = l.TenantId AND (s.ProjectId = l.ProjectId OR (s.ProjectId IS NULL AND l.ProjectId IS NULL))
                    AND (s.VersionStatus <> N'Draft' OR s.InFlight = 1)
                    AND cp.TargetType COLLATE Latin1_General_CI_AS = d.TargetType COLLATE Latin1_General_CI_AS
                    AND cp.ScopeName COLLATE Latin1_General_CI_AS = d.ScopeName COLLATE Latin1_General_CI_AS)
ORDER BY t.Name, c.Name, Project;
GO

-- ---------------------------------------------------------------------------------------------------------------------
-- 4. Declaration only, not carried over
-- ---------------------------------------------------------------------------------------------------------------------
-- One row per (tenant, project, declared pair) whose graph read found no connection with that pair. "Ambiguous" means several connections share the pair; "No connection" means none does
-- (a platform-wide scope such as HttpApi/invoke, which needs no link). The scope name is shown because it is an operator-curated catalog name, never a secret value.
SELECT t.Name AS Tenant, COALESCE(p.Name, N'(Workflows outside a project)') AS Project, d.TargetType, d.ScopeName,
       CASE WHEN m.Matches > 1 THEN N'Ambiguous: ' + CONVERT(NVARCHAR(10), m.Matches) + N' connections have this pair' ELSE N'No connection has this pair' END AS Reason,
       COUNT(DISTINCT d.WorkflowVersionId) AS WorkflowVersions
FROM registry.CredentialScopeDeclarations d
INNER JOIN #Scope s ON s.WorkflowVersionId = d.WorkflowVersionId
INNER JOIN tenancy.Tenants t ON t.TenantId = s.TenantId
LEFT JOIN projects.Projects p ON p.ProjectId = s.ProjectId
CROSS APPLY (SELECT COUNT(*) AS Matches FROM #ConnPair x
             WHERE x.TenantId = s.TenantId
               AND x.TargetType COLLATE Latin1_General_CI_AS = d.TargetType COLLATE Latin1_General_CI_AS
               AND x.ScopeName COLLATE Latin1_General_CI_AS = d.ScopeName COLLATE Latin1_General_CI_AS) m
WHERE m.Matches <> 1
  AND NOT EXISTS (SELECT 1 FROM #Used u INNER JOIN #ConnPair uc ON uc.ConnectionId = u.ConnectionId AND uc.TenantId = s.TenantId
                  WHERE u.WorkflowVersionId = d.WorkflowVersionId
                    AND uc.TargetType COLLATE Latin1_General_CI_AS = d.TargetType COLLATE Latin1_General_CI_AS
                    AND uc.ScopeName COLLATE Latin1_General_CI_AS = d.ScopeName COLLATE Latin1_General_CI_AS)
GROUP BY t.Name, p.Name, d.TargetType, d.ScopeName, m.Matches
ORDER BY CASE WHEN m.Matches > 1 THEN 0 ELSE 1 END, t.Name, Project, d.TargetType, d.ScopeName;
GO

DROP TABLE #Used;
DROP TABLE #Pins;
DROP TABLE #ConnPair;
DROP TABLE #Scope;
GO
