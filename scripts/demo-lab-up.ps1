<#
.SYNOPSIS
    Starts the AP demo lab: mail server container, ERP database, ERP API and supplier portal. DEVELOPMENT ONLY.
.DESCRIPTION
    File: demo-lab-up.ps1. Idempotent: safe to run again. Steps: check docker; start the mail container and wait for it;
    generate local secrets; publish the four lab projects (only when stale); create the DemoLabErp database when missing;
    seed it and create the read-only and payments-writer logins; start the ERP API (6610), supplier portal (6620) and the IMAPS proxy (6628, TLS in front of the plaintext IMAP port) as background processes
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
# Steps: find the newest source file time, compare with the main DLL time; when stale, stop that app if it is running from an
# earlier start (its files are locked otherwise; the start step below starts it again), then run dotnet publish (Release).
function Publish-LabProject {
    param([string]$Name)
    $proj = Join-Path $script:LabRoot "$Name\AgentPlatform.DemoLab.$(Get-ToolAssembly $Name).csproj"
    $outDir = Join-Path $script:PublishDir $Name
    $dll = Join-Path $outDir "AgentPlatform.DemoLab.$(Get-ToolAssembly $Name).dll"
    $sources = @(Get-ChildItem (Join-Path $script:LabRoot $Name) -Recurse -Include *.cs, *.csproj, *.sql -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }) + @(Get-ChildItem (Join-Path $script:LabRoot 'shared') -Filter *.cs -File)
    $newest = ($sources | Measure-Object -Property LastWriteTime -Maximum).Maximum
    if ((Test-Path $dll) -and (Get-Item $dll).LastWriteTime -gt $newest) { Write-Step "publish ${Name}: up to date"; return }
    if ($Name -in @('erp-api', 'supplier-portal', 'imaps-proxy') -and (Test-Path (Join-Path $script:RunDir "$Name.pid"))) {
        Write-Step "$Name is running an older build; stopping it before publishing"
        Stop-LabProcess -Name $Name
    }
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
foreach ($p in 'erp-db', 'erp-api', 'supplier-portal', 'invoice-generator', 'imaps-proxy') { Publish-LabProject $p }
$env:DEMOLAB_ROOT = $script:LabRoot
Invoke-LabTool 'erp-db' @('secrets')
Ensure-LabSecret 'DEMOLAB_MAIL_PASSWORD'
Ensure-LabSecret 'DEMOLAB_NOTIFICATIONS_PASSWORD'
if ($UseContainerSql) { Ensure-LabSecret 'MSSQL_SA_PASSWORD' }

$profiles = @('demo-lab')
if ($UseContainerSql) { $profiles += 'demo-lab-mssql' }
Write-Step "starting containers (profiles: $($profiles -join ', '))"
Invoke-LabCompose -Profiles $profiles -ComposeArgs @('up', '-d')
if (-not (Wait-Port -Port $script:MailUiPort -TimeoutSec 60)) { throw "Mail web UI ($script:MailUiPort) did not open within 60 seconds. Check: docker compose logs." }
if (-not (Wait-Http -Url "$script:MailApi/api/version" -TimeoutSec 60)) { throw 'Mail server API did not answer within 60 seconds.' }
if (-not (Wait-Port -Port $script:ImapPort -TimeoutSec 30)) { throw "IMAP ($script:ImapPort) did not open." }
Write-Step "mail server ready (SMTP $script:SmtpPort, IMAP $script:ImapPort, UI $script:MailUiPort)"
if ($UseContainerSql) {
    if (-not (Wait-Port -Port $script:SqlPort -TimeoutSec 90)) { throw "SQL container ($script:SqlPort) did not open within 90 seconds." }
}

New-LabDatabase
$admin = Get-AdminConnection -UseContainerSql:$UseContainerSql -Database $script:DatabaseName
Write-Step 'seeding ERP data (skipped when already seeded) and creating the read-only login'
# The admin connection goes to the tool through the environment, not the command line (which other processes can read).
$secrets = Read-LabEnv
$prev = $env:DEMOLAB_READER_PASSWORD
$prevWriter = $env:DEMOLAB_PAYMENTS_WRITER_PASSWORD
$prevAdmin = $env:DEMOLAB_ERP_ADMIN_CONNECTION
$env:DEMOLAB_ERP_ADMIN_CONNECTION = $admin
try {
    Invoke-LabTool 'erp-db' @('seed')
    $env:DEMOLAB_READER_PASSWORD = $secrets['DEMOLAB_READER_PASSWORD']
    Invoke-LabTool 'erp-db' @('readonly-login')
    # The payments writer (INSERT and SELECT on ap.ApprovedPayments only) is the login the workflow's payments sink will use.
    $env:DEMOLAB_PAYMENTS_WRITER_PASSWORD = $secrets['DEMOLAB_PAYMENTS_WRITER_PASSWORD']
    Invoke-LabTool 'erp-db' @('payments-login')
} finally { $env:DEMOLAB_READER_PASSWORD = $prev; $env:DEMOLAB_PAYMENTS_WRITER_PASSWORD = $prevWriter; $env:DEMOLAB_ERP_ADMIN_CONNECTION = $prevAdmin }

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

# IMAPS front: email intake refuses plaintext IMAP, and smtp4dev has no IMAPS. The proxy makes its own certificate on first start.
New-Item -ItemType Directory -Force -Path $script:ImapsDir | Out-Null
Start-LabProcess -Name 'imaps-proxy' -Dll (Join-Path $script:PublishDir 'imaps-proxy\AgentPlatform.DemoLab.ImapsProxy.dll') -EnvVars @{
    ASPNETCORE_ENVIRONMENT = 'Development'
    DEMOLAB_IMAPS_PORT     = "$script:ImapsPort"
    DEMOLAB_IMAP_PORT      = "$script:ImapPort"
    DEMOLAB_IMAPS_DIR      = $script:ImapsDir
}
if (-not (Wait-Port -Port $script:ImapsPort -TimeoutSec 30)) { throw "IMAPS proxy ($script:ImapsPort) did not open. See $script:RunDir\imaps-proxy.log" }

if (-not (Wait-Http -Url "$script:ErpUrl/api/v1/health" -TimeoutSec 60)) { throw "ERP API health did not answer. See $script:RunDir\erp-api.err.log" }
if (-not (Wait-Http -Url "$script:PortalUrl/login" -TimeoutSec 60)) { throw "Portal login page did not answer. See $script:RunDir\supplier-portal.err.log" }

Write-Host ''
Write-Host '==== AP demo lab is up (development only) ===='
Write-Host "ERP API       $script:ErpUrl   (health: /api/v1/health, OpenAPI: /openapi.json, header X-Api-Key)"
Write-Host "Supplier portal $script:PortalUrl   (ap-clerk sees every vendor; supplier1..supplier4 see V1001..V1004)"
Write-Host "Mail UI       $script:MailApi   (mailboxes ap-invoices and ap-notifications)"
Write-Host "SMTP          127.0.0.1:$script:SmtpPort   IMAP (plaintext, lab tools only) 127.0.0.1:$script:ImapPort   users $script:MailUser, $script:NotifyUser"
$pinFile = Join-Path $script:ImapsDir 'pin.txt'
$pin = if (Test-Path $pinFile) { (Get-Content $pinFile -Raw).Trim() } else { '(not written yet: see imaps-proxy.log)' }
Write-Host "IMAPS         127.0.0.1:$script:ImapsPort   (use this for email intake; EmailIntake:Development:PinnedSpkiSha256 = $pin)"
Write-Host "SQL           $(if ($UseContainerSql) { "127.0.0.1,$script:SqlPort (container)" } else { '.\SRI' }) database $script:DatabaseName, read-only login $script:ReaderLogin, payments writer login $script:WriterLogin"
Write-Host "Secrets       $script:EnvFile (git-ignored)"
if ($ShowSecrets) {
    Write-Host "ERP API key     $($secrets['DEMOLAB_ERP_API_KEY'])"
    Write-Host "Portal password $($secrets['DEMOLAB_PORTAL_PASSWORD'])"
    $all = Read-LabEnv
    Write-Host "Mail password   $($all['DEMOLAB_MAIL_PASSWORD'])"
    Write-Host "Notifications mailbox password   $($all['DEMOLAB_NOTIFICATIONS_PASSWORD'])"
    Write-Host "Payments writer password         $($all['DEMOLAB_PAYMENTS_WRITER_PASSWORD'])"
}
Write-Host "Logs / PIDs   $script:RunDir"
