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
#   2. Close the three PowerShell WINDOWS this script itself opened on its
#      last run, not just the process inside them - added 2026-11-01 per the
#      user's own request ("update the script to close the existing terminals
#      and start"). Each window's own process id is recorded in
#      .dev-services-windows.json (gitignored, machine-local) right after it's
#      opened below; this step reads that file back and closes each one, so a
#      re-run never leaves a pile of dead, empty terminal windows behind.
#      Killing the window does NOT kill the `dotnet run`/`npm run dev`
#      process running inside it (Windows doesn't cascade Stop-Process to
#      children by default) - that's still step 3's job.
#   3. Stop whatever process is currently bound to the Gateway/Registry ports,
#      if any. This is not cleanup for its own sake: every one of these
#      services is a long-running `dotnet run`, and a stale instance from
#      before your latest edit is exactly what silently serves old behavior
#      and makes a real change look like it did nothing. Re-running this
#      script after every change is how you avoid that.
#   4. `dotnet build` the whole solution once (with -nodeReuse:false, so no idle MSBuild
#      worker processes stay behind holding memory), unless -SkipBuild is passed -
#      so a real compile error is caught here, as a clear failure, instead of
#      surfacing later as a confusing MSB3026/MSB3027 file-lock error from a
#      `dotnet run --no-build` racing a half-finished build.
#   5. Start the Gateway, the Registry, and the Console dev server, each in
#      its own visible PowerShell window (not a hidden background job) so
#      their real logs - including the Console dev server's actual chosen
#      port, which shifts if 5173 is already taken - stay on screen. Each
#      window's own process id is saved back to .dev-services-windows.json
#      for step 2 to find on the NEXT run.
#   6. Poll each one until it actually answers HTTP, not a fixed sleep.
#
# Every step is safe to re-run: closing an already-closed window, stopping an
# already-stopped process, and starting fresh after stopping are all no-ops/
# the whole point.
#
# Added 2026-11-03 (Studio feature pass - "make workflows actually runnable"): three BACKGROUND
# services join the three above, because without them a Studio "Run" or a schedule could never
# complete anything:
#   - Agent Runner Worker: the Durable Task worker that actually executes a dispatched run. Before
#     this, the Gateway happily queued a run into DTF and nothing ever picked it up.
#   - Workflow Registry Worker: the polling loop that fires enabled Cron (scheduled) triggers. Without
#     it a schedule created in Studio would never fire.
#   - Approvals API (http://localhost:5299, the address the Runner's ApprovalsHitlBaseAddress defaults
#     to): an approval.human node calls it to create its task; without it such a run fails at that node.
# These have no HTTP port to probe or free, so "stop the stale one" works on the recorded window's
# whole process tree instead (Stop-ProcessTree) - never by process name, so another developer-started
# dotnet process is never touched.
#
# Added 2026-11-05: the Credential Broker (http://localhost:8443, the Runner's CredentialBrokerBaseAddress
# default). Every toolkit.http and notify.webhook node checks out a lease from it before it calls
# anything. It needs no Vault or Docker here: its default secret backend is in memory.

[CmdletBinding()]
param(
    # Native SQL Server instance to check for reachability before starting
    # anything - same default this repo's other dev tooling already uses.
    [string]$SqlInstance = ".\SRI",

    # Skip the solution-wide `dotnet build` - use when you've already built
    # (or are about to let a subagent/IDE build) and just want a fast restart.
    [switch]$SkipBuild,

    [int]$GatewayPort = 5000,
    [int]$RegistryPort = 5130,
    # Where the Runner's approval.human node expects the Approvals API (AgentRunner.Worker's
    # ApprovalsHitlBaseAddress default) - keep in step with that setting if you change it.
    [int]$ApprovalsPort = 5299,
    # Where the Runner expects the Credential Broker (AgentRunner.Worker's CredentialBrokerBaseAddress
    # default) - keep in step with that setting if you change it.
    [int]$CredentialBrokerPort = 8443
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$windowStateFile = Join-Path $PSScriptRoot ".dev-services-windows.json"

function Write-Step {
    param([string]$Message)
    Write-Host "==> $Message" -ForegroundColor Cyan
}

# Closes the actual terminal windows this script opened on its last run (see this file's own
# header, step 2) - reads the PIDs .dev-services-windows.json recorded, not a port/process-name
# guess, so it only ever touches windows THIS script itself opened.
function Close-TrackedWindows {
    if (-not (Test-Path $windowStateFile)) {
        return
    }
    $tracked = Get-Content $windowStateFile -Raw | ConvertFrom-Json
    # Only these three properties are window PIDs - ConsolePort (read separately, by the Console
    # port-cleanup step below) is not a process id and must not be passed to Stop-Process.
    foreach ($label in @('Gateway', 'Registry', 'Console', 'Runner', 'RegistryWorker', 'Approvals', 'CredentialBroker')) {
        $windowPid = $tracked.$label
        if (-not $windowPid) {
            continue
        }
        $proc = Get-Process -Id $windowPid -ErrorAction SilentlyContinue
        if ($proc) {
            Write-Host "    Closing previous $label terminal window (PID $windowPid)" -ForegroundColor Yellow
            # Workers have no port for Stop-ProcessOnPort to find, so end the window's whole
            # process tree (the `dotnet run` host and its child) - see this file's header.
            Stop-ProcessTree -RootPid $windowPid
        }
    }
}

# Kills a process and every descendant, children first. Uses the parent-pid relationship from WMI,
# so it only ever touches processes this script's own recorded window started.
function Stop-ProcessTree {
    param([int]$RootPid)
    $children = Get-CimInstance Win32_Process -Filter "ParentProcessId = $RootPid" -ErrorAction SilentlyContinue
    foreach ($child in $children) {
        Stop-ProcessTree -RootPid $child.ProcessId
    }
    Stop-Process -Id $RootPid -Force -ErrorAction SilentlyContinue
}

# Opens one service's PowerShell window with a title naming the service, so six identical-looking
# terminals can be told apart. The title is set inside the window because Start-Process has no
# title option for a console window.
function Start-ServiceWindow {
    param([string]$Title, [string]$Command)
    return Start-Process powershell -ArgumentList @(
        '-NoExit', '-Command',
        "`$Host.UI.RawUI.WindowTitle = 'AgentPlatform - $Title'; $Command"
    ) -WindowStyle Normal -PassThru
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

Write-Step "Closing previously opened terminal windows"
$previousState = if (Test-Path $windowStateFile) { Get-Content $windowStateFile -Raw | ConvertFrom-Json } else { $null }
Close-TrackedWindows

Write-Step "Stopping any stale Gateway/Registry/Console instances"
Stop-ProcessOnPort -Port $GatewayPort -Label "Gateway"
Stop-ProcessOnPort -Port $RegistryPort -Label "Registry"
# The Console dev server's port is dynamic (Vite picks the next free one from 5173 if taken), so
# unlike Gateway/Registry there's no fixed port to target here on a first run - only once a previous
# run recorded which one it actually landed on (closing the window above never kills this process;
# Windows doesn't cascade Stop-Process to children).
if ($previousState -and $previousState.ConsolePort) {
    Stop-ProcessOnPort -Port $previousState.ConsolePort -Label "Console"
}
Stop-ProcessOnPort -Port $ApprovalsPort -Label "Approvals API"
Stop-ProcessOnPort -Port $CredentialBrokerPort -Label "Credential Broker"
# (The Runner and Registry workers have no port; Close-TrackedWindows above already ended their trees.)

if (-not $SkipBuild) {
    Write-Step "Building the solution"
    Push-Location $repoRoot
    try {
        # -nodeReuse:false: do not leave idle MSBuild worker processes running after the build.
        # On a 16 GB machine those workers (about 1.5 GB) starved SQL Server of memory (2026-11-11).
        dotnet build AgentOrchestrationPlatform.sln -v quiet -nodeReuse:false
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
$gatewayWindow = Start-ServiceWindow -Title "Gateway :$GatewayPort" -Command "cd '$repoRoot'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.WebApiGateway.Api/AgentPlatform.WebApiGateway.Api.csproj --urls http://localhost:$GatewayPort --no-build"

Write-Step "Starting the Workflow Registry API (http://localhost:$RegistryPort)"
$registryWindow = Start-ServiceWindow -Title "Registry :$RegistryPort" -Command "cd '$repoRoot'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.WorkflowRegistry.Api/AgentPlatform.WorkflowRegistry.Api.csproj --urls http://localhost:$RegistryPort --no-build"

Write-Step "Starting the Console (Studio UI) dev server"
# Runs Vite directly rather than `npm run dev`: npm overwrites the window title with its own command
# line while it runs, which would undo the name. "dev" in package.json is just `vite`, so nothing is lost.
$consoleWindow = Start-ServiceWindow -Title "Console (Studio UI)" -Command "cd '$repoRoot\frontend\console'; node node_modules/vite/bin/vite.js"

Write-Step "Starting the Approvals API (http://localhost:$ApprovalsPort)"
$approvalsWindow = Start-ServiceWindow -Title "Approvals API :$ApprovalsPort" -Command "cd '$repoRoot'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.ApprovalsHitl.Api/AgentPlatform.ApprovalsHitl.Api.csproj --urls http://localhost:$ApprovalsPort --no-build"

Write-Step "Starting the Credential Broker (http://localhost:$CredentialBrokerPort)"
# The configuration-key override, not --urls: the Broker's appsettings.json sets the Kestrel endpoint,
# and --urls has no effect against that.
$credentialBrokerWindow = Start-ServiceWindow -Title "Credential Broker :$CredentialBrokerPort" -Command "cd '$repoRoot'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.CredentialBroker.Api/AgentPlatform.CredentialBroker.Api.csproj --no-build -- --Kestrel:Endpoints:Http:Url=http://localhost:$CredentialBrokerPort"

Write-Step "Starting the Agent Runner Worker (executes dispatched runs; no HTTP port)"
# ServedEnvironment defaults to Dev, matching the Gateway's Gateway:Environment - both must agree or
# a run is queued for an environment the worker will not serve.
$runnerWindow = Start-ServiceWindow -Title "Agent Runner Worker" -Command "cd '$repoRoot'; `$env:DOTNET_ENVIRONMENT = 'Development'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.AgentRunner.Worker/AgentPlatform.AgentRunner.Worker.csproj --no-build"

Write-Step "Starting the Workflow Registry Worker (fires scheduled triggers; no HTTP port)"
$registryWorkerWindow = Start-ServiceWindow -Title "Registry Worker (schedules)" -Command "cd '$repoRoot'; `$env:DOTNET_ENVIRONMENT = 'Development'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentPlatform.WorkflowRegistry.Worker/AgentPlatform.WorkflowRegistry.Worker.csproj --no-build"

Write-Step "Waiting for the HTTP services to come up"
Wait-ForHttp -Url "http://localhost:$GatewayPort/health" -Label "Gateway" | Out-Null
Wait-ForHttp -Url "http://localhost:$RegistryPort/health" -Label "Registry" | Out-Null
# Any HTTP answer (even 404) proves the Approvals API is listening; it has no /health route.
Wait-ForHttp -Url "http://localhost:$ApprovalsPort/" -Label "Approvals API" | Out-Null
# Same: any HTTP answer proves it is listening.
Wait-ForHttp -Url "http://localhost:$CredentialBrokerPort/" -Label "Credential Broker" | Out-Null
Write-Host "    Runner Worker and Registry Worker have no port to probe - check their own windows for 'Application started'." -ForegroundColor Yellow
$consolePort = Wait-ForConsole

# Record this run's window PIDs (and the Console's actual port, which is only known now) so the
# NEXT run can close these exact windows and free this exact port - see Close-TrackedWindows and
# this file's own header, steps 2-3.
@{
    Gateway     = $gatewayWindow.Id
    Registry    = $registryWindow.Id
    Console     = $consoleWindow.Id
    Runner         = $runnerWindow.Id
    RegistryWorker = $registryWorkerWindow.Id
    Approvals      = $approvalsWindow.Id
    CredentialBroker = $credentialBrokerWindow.Id
    ConsolePort = $consolePort
} | ConvertTo-Json | Set-Content -Path $windowStateFile -Encoding utf8

Write-Host ""
Write-Host "Done. Seven windows are now running:" -ForegroundColor Green
Write-Host "  Gateway  : http://localhost:$GatewayPort"
Write-Host "  Registry : http://localhost:$RegistryPort"
Write-Host "  Approvals: http://localhost:$ApprovalsPort"
Write-Host "  Credential Broker: http://localhost:$CredentialBrokerPort"
Write-Host "  Runner Worker + Registry Worker: background windows (no port)"
if ($consolePort) {
    Write-Host "  Console  : http://localhost:$consolePort"
} else {
    Write-Host "  Console  : check its own window for the port Vite picked"
}
Write-Host ""
Write-Host "Re-run this script (.\scripts\dev-services-up.ps1) any time after making a change -" -ForegroundColor Yellow
Write-Host "it closes these windows (and their process trees) and frees their ports first, so you're always looking at" -ForegroundColor Yellow
Write-Host "fresh windows running your latest code, never a pile of stale ones." -ForegroundColor Yellow
