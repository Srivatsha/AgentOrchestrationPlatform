<#
.SYNOPSIS
    Starts the AP demo lab: mail server container, ERP database, ERP API and supplier portal. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-up.ps1. Idempotent: safe to run again. Steps: check docker; start the mail container and wait for it;
    generate local secrets; publish the four lab projects (only when stale); create the DemoLabErp database when missing;
    seed it and create the read-only login; start the ERP API (6610) and supplier portal (6620) as background processes
    with PID files and logs in demo-lab/.local/run; verify both respond; print a summary (no secrets).
.PARAMETER UseContainerSql
    Use the optional SQL Server container (profile demo-lab-mssql, port 6633) instead of the local .\SRI instance.
.PARAMETER ShowSecrets
    Also print the ERP API key and the portal password (otherwise only the path of demolab.env is shown).
.EXAMPLE
    scripts\demo-lab-up.ps1
#>
[CmdletBinding()]
param([switch]$UseContainerSql, [switch]$ShowSecrets)

. (Join-Path $PSScriptRoot 'demo-lab-common.ps1')

# Publishes one project to demo-lab/.local/publish/<name> when its output is missing or older than its sources.
# Steps: find the newest source file time, compare with the main DLL time, run dotnet publish (Release) when stale.
function Publish-LabProject {
    param([string]$Name)
    $proj = Join-Path $script:LabRoot "$Name\AgentPlatform.DemoLab.$(Get-ToolAssembly $Name).csproj"
    $outDir = Join-Path $script:PublishDir $Name
    $dll = Join-Path $outDir "AgentPlatform.DemoLab.$(Get-ToolAssembly $Name).dll"
    $sources = @(Get-ChildItem (Join-Path $script:LabRoot $Name) -Recurse -Include *.cs, *.csproj, *.sql -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }) + @(Get-ChildItem (Join-Path $script:LabRoot 'shared') -Filter *.cs -File)
    $newest = ($sources | Measure-Object -Property LastWriteTime -Maximum).Maximum
    if ((Test-Path $dll) -and (Get-Item $dll).LastWriteTime -gt $newest) { Write-Step "publish ${Name}: up to date"; return }
    Write-Step "publish $Name (Release)"
    & dotnet publish $proj -c Release -o $outDir --nologo -v:q -nodeReuse:false | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $Name (exit $LASTEXITCODE)." }
}

# Creates the lab database when it does not exist (never touches any other database).
# Steps: guard the name, connect to master, check DB_ID, CREATE DATABASE when null.
function New-LabDatabase {
    Assert-LabDatabase $script:DatabaseName
    $conn = Get-AdminConnection -UseContainerSql:$UseContainerSql
    $id = Invoke-SqlScalar $conn "SELECT DB_ID(N'$($script:DatabaseName)')"
    if ($id -is [DBNull] -or $null -eq $id) {
        Write-Step "creating database $($script:DatabaseName)"
        Invoke-SqlScalar $conn "CREATE DATABASE [$($script:DatabaseName)]" | Out-Null
    } else { Write-Step "database $($script:DatabaseName) already exists" }
}

Write-Step "repo root: $script:RepoRoot"
New-Item -ItemType Directory -Force -Path $script:RunDir | Out-Null
Assert-Docker

# Secrets first, because the compose file reads the mail and sa passwords from the env file.
Write-Step 'generating local secrets (git-ignored)'
foreach ($p in 'erp-db', 'erp-api', 'supplier-portal', 'invoice-generator') { Publish-LabProject $p }
$env:DEMOLAB_ROOT = $script:LabRoot
Invoke-LabTool 'erp-db' @('secrets')
Ensure-LabSecret 'DEMOLAB_MAIL_PASSWORD'
if ($UseContainerSql) { Ensure-LabSecret 'MSSQL_SA_PASSWORD' }

$profiles = @('demo-lab')
if ($UseContainerSql) { $profiles += 'demo-lab-mssql' }
Write-Step "starting containers (profiles: $($profiles -join ', '))"
Invoke-LabCompose -Profiles $profiles -ComposeArgs @('up', '-d')
if (-not (Wait-Port -Port 6627 -TimeoutSec 60)) { throw 'Mail web UI (6627) did not open within 60 seconds. Check: docker compose logs.' }
if (-not (Wait-Http -Url "$script:MailApi/api/version" -TimeoutSec 60)) { throw 'Mail server API did not answer within 60 seconds.' }
if (-not (Wait-Port -Port 6626 -TimeoutSec 30)) { throw 'IMAP (6626) did not open.' }
Write-Step 'mail server ready (SMTP 6625, IMAP 6626, UI 6627)'
if ($UseContainerSql) {
    if (-not (Wait-Port -Port 6633 -TimeoutSec 90)) { throw 'SQL container (6633) did not open within 90 seconds.' }
}

New-LabDatabase
$admin = Get-AdminConnection -UseContainerSql:$UseContainerSql -Database $script:DatabaseName
Write-Step 'seeding ERP data (skipped when already seeded) and creating the read-only login'
# The admin connection goes to the tool through the environment, not the command line (which other processes can read).
$secrets = Read-LabEnv
$prev = $env:DEMOLAB_READER_PASSWORD
$prevAdmin = $env:DEMOLAB_ERP_ADMIN_CONNECTION
$env:DEMOLAB_ERP_ADMIN_CONNECTION = $admin
try {
    Invoke-LabTool 'erp-db' @('seed')
    $env:DEMOLAB_READER_PASSWORD = $secrets['DEMOLAB_READER_PASSWORD']
    Invoke-LabTool 'erp-db' @('readonly-login')
} finally { $env:DEMOLAB_READER_PASSWORD = $prev; $env:DEMOLAB_ERP_ADMIN_CONNECTION = $prevAdmin }

$invoiceDir = Join-Path $script:LocalDir 'portal\invoices'
New-Item -ItemType Directory -Force -Path $invoiceDir | Out-Null

Start-LabProcess -Name 'erp-api' -Dll (Join-Path $script:PublishDir 'erp-api\AgentPlatform.DemoLab.ErpApi.dll') -EnvVars @{
    ASPNETCORE_ENVIRONMENT = 'Development'
    DEMOLAB_ERP_API_KEY    = $secrets['DEMOLAB_ERP_API_KEY']
    DEMOLAB_ERP_CONNECTION = (Get-ReaderConnection -UseContainerSql:$UseContainerSql)
    DEMOLAB_ERP_URL        = $script:ErpUrl
}
Start-LabProcess -Name 'supplier-portal' -Dll (Join-Path $script:PublishDir 'supplier-portal\AgentPlatform.DemoLab.SupplierPortal.dll') -EnvVars @{
    ASPNETCORE_ENVIRONMENT      = 'Development'
    DEMOLAB_PORTAL_PASSWORD     = $secrets['DEMOLAB_PORTAL_PASSWORD']
    DEMOLAB_PORTAL_INVOICE_DIR  = $invoiceDir
    DEMOLAB_PORTAL_URL          = $script:PortalUrl
}

if (-not (Wait-Http -Url "$script:ErpUrl/api/v1/health" -TimeoutSec 60)) { throw "ERP API health did not answer. See $script:RunDir\erp-api.err.log" }
if (-not (Wait-Http -Url "$script:PortalUrl/login" -TimeoutSec 60)) { throw "Portal login page did not answer. See $script:RunDir\supplier-portal.err.log" }

Write-Host ''
Write-Host '==== AP demo lab is up (development only) ===='
Write-Host "ERP API       $script:ErpUrl   (health: /api/v1/health, OpenAPI: /openapi.json, header X-Api-Key)"
Write-Host "Supplier portal $script:PortalUrl   (ap-clerk sees every vendor; supplier1..supplier4 see V1001..V1004)"
Write-Host "Mail UI       $script:MailApi   (mailbox ap-invoices)"
Write-Host "SMTP          127.0.0.1:6625   IMAP 127.0.0.1:6626   user $script:MailUser"
Write-Host "SQL           $(if ($UseContainerSql) { '127.0.0.1,6633 (container)' } else { '.\SRI' }) database $script:DatabaseName, read-only login demolab_reader"
Write-Host "Secrets       $script:EnvFile (git-ignored)"
if ($ShowSecrets) {
    Write-Host "ERP API key     $($secrets['DEMOLAB_ERP_API_KEY'])"
    Write-Host "Portal password $($secrets['DEMOLAB_PORTAL_PASSWORD'])"
    Write-Host "Mail password   $((Read-LabEnv)['DEMOLAB_MAIL_PASSWORD'])"
}
Write-Host "Logs / PIDs   $script:RunDir"
