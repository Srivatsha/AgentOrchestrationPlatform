# dev-services-up.ps1: one-command restart of the application-level services
# used to validate Workflow Studio / Console changes end to end on this dev
# machine - the Web API Gateway, the Workflow Registry API, and the Console
# (Studio) Vite dev server. Deliberately a sibling of scripts/dev-up.ps1, not
# a change to it: dev-up.ps1's own job stops at infra (SQL Server/Vault) plus
# schema migrations - its final "Next:" message already defers starting any
# application process to the reader. This script is that next step, and the
# one meant to be re-run after every code change you want to see live, not
# just once after cloning.
#
# What it actually does, in order:
#   1. Check that .\SRI/AgentPlatformDev (or -SqlInstance) is reachable - a
#      warning, not a hard failure, since the services below will simply fail
#      their own first real query if it isn't, with a clearer error than this
#      script could give up front.
#   2. Stop whatever process is currently bound to the Gateway/Registry ports,
#      if any. This is not cleanup for its own sake: every one of these
#      services is a long-running `dotnet run`, and a stale instance from
#      before your latest edit is exactly what silently serves old behavior
#      and makes a real change look like it did nothing. Re-running this
#      script after every change is how you avoid that.
#   3. `dotnet build` the whole solution once, unless -SkipBuild is passed -
#      so a real compile error is caught here, as a clear failure, instead of
#      surfacing later as a confusing MSB3026/MSB3027 file-lock error from a
#      `dotnet run --no-build` racing a half-finished build.
#   4. Start the Gateway, the Registry, and the Console dev server, each in
#      its own visible PowerShell window (not a hidden background job) so
#      their real logs - including the Console dev server's actual chosen
#      port, which shifts if 5173 is already taken - stay on screen.
#   5. Poll each one until it actually answers HTTP, not a fixed sleep.
#
# Every step is safe to re-run: stopping an already-stopped process is a
# no-op, and starting fresh after stopping is the whole point.

[CmdletBinding()]
param(
    # Native SQL Server instance to check for reachability before starting
    # anything - same default this repo's other dev tooling already uses.
    [string]$SqlInstance = ".\SRI",

    # Skip the solution-wide `dotnet build` - use when you've already built
    # (or are about to let a subagent/IDE build) and just want a fast restart.
    [switch]$SkipBuild,

    [int]$GatewayPort = 5000,
    [int]$RegistryPort = 5130
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

function Write-Step {
    param([string]$Message)
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Test-SqlInstanceReachable {
    param([string]$Instance)
    $sqlcmd = Get-Command sqlcmd -ErrorAction SilentlyContinue
    if (-not $sqlcmd) {
        Write-Verbose "sqlcmd not found on PATH; skipping the reachability check."
        return $false
    }
    try {
        & sqlcmd -S $Instance -E -Q "SELECT 1" -C -b *> $null
        return $LASTEXITCODE -eq 0
    } catch {
        return $false
    }
}

function Stop-ProcessOnPort {
    param([int]$Port, [string]$Label)
    $conns = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
    foreach ($conn in $conns) {
        $pid_ = $conn.OwningProcess
        try {
            Write-Host "    Stopping stale $Label process on port $Port (PID $pid_)" -ForegroundColor Yellow
            Stop-Process -Id $pid_ -Force -ErrorAction Stop
        } catch {
            Write-Warning "    Could not stop PID $pid_ on port $Port - it may already be gone: $_"
        }
    }
}

function Wait-ForHttp {
    param([string]$Url, [string]$Label, [int]$TimeoutSeconds = 60)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $resp = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 3 -ErrorAction Stop
            Write-Host "    $Label is up (HTTP $($resp.StatusCode))" -ForegroundColor Green
            return $true
        } catch [System.Net.WebException] {
            # Any real HTTP response - even an error status like 401/404 - means the server is
            # genuinely up and answering; only a connection failure (caught below) means it isn't.
            if ($_.Exception.Response) {
                $status = [int]$_.Exception.Response.StatusCode
                Write-Host "    $Label is up (HTTP $status)" -ForegroundColor Green
                return $true
            }
        } catch {
            # Connection refused/reset - not up yet, keep polling.
        }
        Start-Sleep -Seconds 1
    }
    Write-Warning "    $Label did not respond within $TimeoutSeconds seconds - check its own window for the real error."
    return $false
}

function Wait-ForConsole {
    param([int]$TimeoutSeconds = 60)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $candidatePorts = 5173..5180
    while ((Get-Date) -lt $deadline) {
        foreach ($port in $candidatePorts) {
            try {
                Invoke-WebRequest -Uri "http://localhost:$port" -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop | Out-Null
                Write-Host "    Console dev server is up on http://localhost:$port" -ForegroundColor Green
                return $port
            } catch {
                continue
            }
        }
        Start-Sleep -Seconds 1
    }
    Write-Warning "    Console dev server did not respond on any of 5173-5180 within $TimeoutSeconds seconds - check its own window."
    return $null
}

Write-Step "Checking SQL Server reachability ($SqlInstance)"
if (Test-SqlInstanceReachable -Instance $SqlInstance) {
    Write-Host "    Reachable." -ForegroundColor Green
} else {
    Write-Warning "    Could not reach $SqlInstance - if that's wrong, run scripts\dev-up.ps1 first. Continuing anyway: the services below will fail their first real query with a clearer error if this is a real problem."
}

Write-Step "Stopping any stale Gateway/Registry instances"
Stop-ProcessOnPort -Port $GatewayPort -Label "Gateway"
Stop-ProcessOnPort -Port $RegistryPort -Label "Registry"

if (-not $SkipBuild) {
    Write-Step "Building the solution"
    Push-Location $repoRoot
    try {
        dotnet build AgentOrchestrationPlatform.sln -v quiet
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed - fix the compile error above before starting services."
        }
    } finally {
        Pop-Location
    }
    Write-Host "    Build succeeded." -ForegroundColor Green
} else {
    Write-Host "    Skipped (-SkipBuild)." -ForegroundColor Yellow
}

Write-Step "Starting the Web API Gateway (http://localhost:$GatewayPort)"
Start-Process powershell -ArgumentList @(
    '-NoExit', '-Command',
    "cd '$repoRoot'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.WebApiGateway.Api/AgentPlatform.WebApiGateway.Api.csproj --urls http://localhost:$GatewayPort --no-build"
) -WindowStyle Normal

Write-Step "Starting the Workflow Registry API (http://localhost:$RegistryPort)"
Start-Process powershell -ArgumentList @(
    '-NoExit', '-Command',
    "cd '$repoRoot'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.WorkflowRegistry.Api/AgentPlatform.WorkflowRegistry.Api.csproj --urls http://localhost:$RegistryPort --no-build"
) -WindowStyle Normal

Write-Step "Starting the Console (Studio UI) dev server"
Start-Process powershell -ArgumentList @(
    '-NoExit', '-Command',
    "cd '$repoRoot\frontend\console'; npm run dev"
) -WindowStyle Normal

Write-Step "Waiting for all three to come up"
Wait-ForHttp -Url "http://localhost:$GatewayPort/health" -Label "Gateway" | Out-Null
Wait-ForHttp -Url "http://localhost:$RegistryPort/health" -Label "Registry" | Out-Null
$consolePort = Wait-ForConsole

Write-Host ""
Write-Host "Done. Three windows are now running:" -ForegroundColor Green
Write-Host "  Gateway  : http://localhost:$GatewayPort"
Write-Host "  Registry : http://localhost:$RegistryPort"
if ($consolePort) {
    Write-Host "  Console  : http://localhost:$consolePort"
} else {
    Write-Host "  Console  : check its own window for the port Vite picked"
}
Write-Host ""
Write-Host "Re-run this script (.\scripts\dev-services-up.ps1) any time after making a change -" -ForegroundColor Yellow
Write-Host "it stops any stale instance first, so you're always validating against your latest code." -ForegroundColor Yellow
