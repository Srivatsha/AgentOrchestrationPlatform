<#
.SYNOPSIS
    DEVELOPMENT ONLY (owner, 2026-11-25, testing phase): links every workflow that has no project to its tenant's first active project.

.DESCRIPTION
    Before the New workflow dialog required a project, a workflow created under "All projects" got no project and there is no
    route to move it. This script fixes those rows directly. It is a dev clean-up, not a product feature: it writes no audit record.

    Steps:
      1. Refuse any database other than AgentPlatformDev or AgentPlatformOwnerTest.
      2. For each tenant, take its first active project (oldest CreatedAt, StatusId 1), or the active project named -ProjectName.
      3. List each workflow with no project (not deleted) and the project it would join. A workflow whose name is already used in
         that project is skipped and reported (names are unique per project).
      4. Dry run unless -Apply is given; with -Apply, update the rows in one transaction.

.PARAMETER Database
    AgentPlatformDev (default) or AgentPlatformOwnerTest.

.PARAMETER ProjectName
    Optional: link to the active project with this name (in each tenant that has one) instead of the first project.

.PARAMETER Apply
    Perform the update. Without it the script only prints what it would do.

.EXAMPLE
    scripts\dev-link-orphan-workflows.ps1                 # dry run on AgentPlatformDev
    scripts\dev-link-orphan-workflows.ps1 -Apply          # link them
    scripts\dev-link-orphan-workflows.ps1 -Database AgentPlatformOwnerTest -ProjectName 'Customer Onboarding' -Apply
#>
[CmdletBinding()]
param(
    [ValidateSet('AgentPlatformDev', 'AgentPlatformOwnerTest')]
    [string]$Database = 'AgentPlatformDev',
    [string]$SqlInstance = '.\SRI',
    [string]$ProjectName = '',
    [switch]$Apply
)
$ErrorActionPreference = 'Stop'
# The optional project name is quoted for T-SQL (single quotes doubled); empty means "first active project".
$nameFilter = if ($ProjectName) { "AND Name = N'" + $ProjectName.Replace("'", "''") + "'" } else { '' }

$select = @"
SET NOCOUNT ON;
WITH FirstProject AS (
    SELECT TenantId, ProjectId, Name, ROW_NUMBER() OVER (PARTITION BY TenantId ORDER BY CreatedAt, ProjectId) AS rn
    FROM projects.Projects WHERE StatusId = 1 $nameFilter
)
SELECT w.Name AS Workflow, fp.Name AS TargetProject,
       CASE WHEN fp.ProjectId IS NULL THEN 'skip: tenant has no active project'
            WHEN EXISTS (SELECT 1 FROM registry.WorkflowDefinitions x WHERE x.ProjectId = fp.ProjectId AND x.Name = w.Name AND x.DeletedAt IS NULL) THEN 'skip: name already used in that project'
            ELSE 'link' END AS Action
FROM registry.WorkflowDefinitions w
LEFT JOIN FirstProject fp ON fp.TenantId = w.TenantId AND fp.rn = 1
WHERE w.ProjectId IS NULL AND w.DeletedAt IS NULL
ORDER BY w.TenantId, w.Name;
"@

$update = @"
SET NOCOUNT ON; SET XACT_ABORT ON;
BEGIN TRAN;
WITH FirstProject AS (
    SELECT TenantId, ProjectId, ROW_NUMBER() OVER (PARTITION BY TenantId ORDER BY CreatedAt, ProjectId) AS rn
    FROM projects.Projects WHERE StatusId = 1 $nameFilter
)
UPDATE w SET ProjectId = fp.ProjectId
FROM registry.WorkflowDefinitions w
JOIN FirstProject fp ON fp.TenantId = w.TenantId AND fp.rn = 1
WHERE w.ProjectId IS NULL AND w.DeletedAt IS NULL
  AND NOT EXISTS (SELECT 1 FROM registry.WorkflowDefinitions x WHERE x.ProjectId = fp.ProjectId AND x.Name = w.Name AND x.DeletedAt IS NULL);
SELECT @@ROWCOUNT AS Linked;
COMMIT;
"@

Write-Host "Database: $Database on $SqlInstance" -ForegroundColor Cyan
sqlcmd -S $SqlInstance -E -d $Database -W -s ' | ' -b -Q $select
if ($LASTEXITCODE -ne 0) { throw "Could not read $Database." }

if (-not $Apply) {
    Write-Host "Dry run: nothing changed. Re-run with -Apply to link the rows marked 'link'." -ForegroundColor Yellow
    return
}
sqlcmd -S $SqlInstance -E -d $Database -W -b -Q $update
if ($LASTEXITCODE -ne 0) { throw "The update failed; nothing was changed (one transaction)." }
Write-Host "Done." -ForegroundColor Green
