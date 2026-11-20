# dev-up.ps1: the onboarding script build-devops-infrastructure's Deliverables
# call for - "a new engineer can clone the repo and get the walking-skeleton's
# dependencies running locally in a documented, small number of steps."
# Lives under scripts/, its own top-level folder, separate from
# infra/ (provisioning definitions applied by a separate tool - Terraform/
# kubectl/oc) and .github/workflows/ (CI/CD definitions GitHub itself reads
# from a fixed path) - this is the one artifact meant to be run directly by a
# human on their own machine, so it gets its own place rather than being
# buried under either of those.
#
# PowerShell version (this is a Windows dev machine); scripts/dev-up.sh is
# the Bash equivalent for contributors on macOS/Linux or a CI runner. Kept
# genuinely equivalent rather than one being a stub, since which one a given
# contributor reaches for depends only on their OS.
#
# What this script actually does, in order:
#   1. Detect whether a local SQL Server instance is already reachable
#      (this machine's own .\SRI, or any instance named via -SqlInstance) -
#      if so, skip docker-compose's sqlserver service entirely rather than
#      standing up a redundant second one.
#   2. `docker compose up -d` for whichever of {sqlserver, vault} aren't
#      already covered natively.
#   3. Wait for Vault's health endpoint (SQL Server's own compose healthcheck
#      already gates step 4 via `docker compose up`'s dependency wait, but
#      Vault has no consumer to gate against yet, so this script polls it
#      directly for an honest "ready" signal instead of a fixed sleep).
#   4. Run build-data-model-migrations' real migration+seed tool
#      (src/DataModel/AgentPlatform.DataModel.Migrations) with --seed, so the walking
#      skeleton's Runner/WebApi and any Tier 2+ service have the dev tenant/
#      user/ConnectorRegistry rows they need on first run.
#   5. Install the version-locked Chromium the Browser engine drives, into the git-ignored
#      .browsers folder (scripts/install-browsers.ps1; skipped when already present, and a
#      failure here only warns, so an offline machine still gets the rest; -SkipBrowsers
#      skips it; see docs/local-development.md for the offline install).
#
# Every step is idempotent: re-running this script on a machine that already
# has everything up just confirms it and re-runs the (already-idempotent)
# migration tool, rather than failing or duplicating anything.

[CmdletBinding()]
param(
    # Native SQL Server instance name to check for before falling back to the
    # docker-compose sqlserver service. Defaults to this machine's own
    # documented instance (see docker-compose.yml's header comment).
    [string]$SqlInstance = ".\SRI",

    # Skip the SQL Server availability check and always use docker-compose's
    # sqlserver service - useful on a machine with no native instance at all.
    [switch]$ForceComposeSql,

    # Do not install the Browser engine's Chromium (build-browser-engine). The engine then stays
    # disabled in the dev Runner, which is the default behaviour without browsers.
    [switch]$SkipBrowsers
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

function Write-Step {
    param([string]$Message)
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Test-SqlInstanceReachable {
    param([string]$Instance)
    # sqlcmd against `SELECT 1` is the same shape of check docker-compose.yml's
    # own healthcheck uses for the container SQL Server - one honest
    # "can I actually connect and query" test, not just "is a port open."
    $sqlcmd = Get-Command sqlcmd -ErrorAction SilentlyContinue
    if (-not $sqlcmd) {
        Write-Verbose "sqlcmd not found on PATH; assuming the native instance is not usable from this script."
        return $false
    }
    try {
        & sqlcmd -S $Instance -E -Q "SELECT 1" -C -b *> $null
        return $LASTEXITCODE -eq 0
    } catch {
        return $false
    }
}

Write-Step "Checking for a reachable local SQL Server instance ($SqlInstance)"
$useNativeSql = (-not $ForceComposeSql) -and (Test-SqlInstanceReachable -Instance $SqlInstance)

if ($useNativeSql) {
    Write-Host "    Found native SQL Server at $SqlInstance - skipping docker-compose's sqlserver service." -ForegroundColor Green
    $composeServices = @("vault")
} else {
    Write-Host "    No native SQL Server found (or -ForceComposeSql set) - docker-compose will provide one on localhost,1433." -ForegroundColor Yellow
    $composeServices = @("sqlserver", "vault")
}

Write-Step "Starting docker-compose services: $($composeServices -join ', ')"
Push-Location $repoRoot
try {
    docker compose up -d @composeServices
    if ($LASTEXITCODE -ne 0) {
        throw "docker compose up failed (exit code $LASTEXITCODE). Is Docker Desktop running?"
    }
} finally {
    Pop-Location
}

Write-Step "Waiting for Vault's health endpoint (http://localhost:8200/v1/sys/health)"
$vaultReady = $false
for ($i = 0; $i -lt 30; $i++) {
    try {
        $response = Invoke-WebRequest -Uri "http://localhost:8200/v1/sys/health?standbyok=true" -UseBasicParsing -TimeoutSec 2
        if ($response.StatusCode -eq 200) {
            $vaultReady = $true
            break
        }
    } catch {
        # Not up yet - keep polling rather than failing on the first miss.
    }
    Start-Sleep -Seconds 2
}
if (-not $vaultReady) {
    throw "Vault did not become healthy within 60 seconds. Check `docker compose logs vault`."
}
Write-Host "    Vault is up (dev-mode root token: devonly-root-token - see docker-compose.yml)." -ForegroundColor Green

Write-Step "Applying schema migrations and dev-fixture seed data"
$migrationsProject = Join-Path $repoRoot "src\DataModel\AgentPlatform.DataModel.Migrations"
if (-not $useNativeSql) {
    # docker-compose's sqlserver publishes on localhost,1433 with the sa
    # credential from docker-compose.yml - override the migration tool's
    # default (.\SRI) connection string to point there instead.
    $env:AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING =
        'Server=localhost,1433;Database=AgentPlatformDev;User Id=sa;Password=DevOnly_Passw0rd!;TrustServerCertificate=True;'
}
Push-Location $repoRoot
try {
    dotnet run --project $migrationsProject -- --seed
    if ($LASTEXITCODE -ne 0) {
        throw "Migration/seed tool exited with code $LASTEXITCODE - see its own log output above."
    }
} finally {
    Pop-Location
    Remove-Item Env:\AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING -ErrorAction SilentlyContinue
}

if (-not $SkipBrowsers) {
    Write-Step "Installing the Browser engine's Chromium (idempotent; .browsers folder)"
    try {
        & (Join-Path $PSScriptRoot 'install-browsers.ps1')
    } catch {
        Write-Warning "The browser install failed ($($_.Exception.Message)). The Browser engine stays disabled until you run scripts/install-browsers.ps1 (offline: -From <folder>)."
    }
}

Write-Host ""
Write-Host "Local dev stack is up:" -ForegroundColor Green
Write-Host "  SQL Server : $(if ($useNativeSql) { $SqlInstance } else { 'localhost,1433 (sa / DevOnly_Passw0rd!)' })"
Write-Host "  Vault      : http://localhost:8200 (dev root token: devonly-root-token)"
Write-Host "  Dev data   : dev tenant/user + ConnectorRegistry rows seeded (see src/DataModel/AgentPlatform.DataModel.Migrations/Scripts/DevSeed)"
Write-Host ""
Write-Host "Next: run the walking skeleton's Runner and WebApi (dotnet run --project src/Skeleton/AgentPlatform.Skeleton.Runner"
Write-Host "and src/Skeleton/AgentPlatform.Skeleton.WebApi) - see docs/local-development.md for the full walkthrough."
