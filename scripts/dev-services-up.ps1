# dev-services-up.ps1: one-command restart of the application-level services
# used to validate Workflow Studio / Console changes end to end on this dev
# machine. Since build-platform-api-consolidation there are exactly THREE .NET
# processes plus the Console: the Platform API (the Web API Gateway, Workflow
# Registry API and Approvals API in one host, on one port, with the trigger
# scheduler and the SLA escalations running inside it as lease-guarded background
# services), the Agent Runner Worker, and the Credential Broker; and the Console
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
#   3. Stop whatever process is currently bound to the Platform API port,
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
#   4a. (Added 2026-11-19) Apply pending DbUp migrations and the idempotent dev seed to the services' database
#      (AgentPlatformDev, or -ConnectionString), unless -SkipMigrations. Before this step the script also prints the branch
#      and commit it is starting (warning when the main checkout is not on master), and with -Vault it refuses to start
#      against a dev vault that restarted empty, naming the seed and import scripts to run.
#   5. Start the Platform API, the Runner, the Credential Broker and the Console dev server, each in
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
# Added 2026-11-03 (Studio feature pass - "make workflows actually runnable"): the Agent Runner Worker joins
# the API, because without it a Studio "Run" could never complete anything: it is the Durable Task worker that
# actually executes a dispatched run. It has no HTTP port to probe or free, so "stop the stale one" works on the
# recorded window's whole process tree instead (Stop-ProcessTree) - never by process name, so another
# developer-started dotnet process is never touched.
#
# Changed (build-platform-api-consolidation): the separate Registry API, Registry Worker and Approvals API
# are gone as separate processes. The Registry and Approvals routes are served by the Platform API on its one
# port, scheduled triggers fire from its trigger-scheduler background service, and SLA escalations (which the old
# Approvals Worker never ran in dev) now run too. The Runner reaches the approval-task routes at
# PlatformApi:BaseAddress, which this script points at the Platform API port. No private or symmetric
# service key is placed in the Platform API's environment here.
#
# Added 2026-11-05: the Credential Broker (http://localhost:8443, the Runner's CredentialBrokerBaseAddress
# default). Every toolkit.http and notify.webhook node checks out a lease from it before it calls
# anything. It needs no Vault or Docker here: its default secret backend is in memory.
#
# Added 2026-11-25 (build-setup-getting-started): the Broker window also loads the dev logins from scripts\.logs\dev-logins.json
# (created on first run, seeded with the demo lab reader when demo-lab\.local\demolab.env exists; never overwritten), replacing the
# retired dev-broker-with-lab-login.ps1 and dev-seed-connector-secret.ps1. Not done with -Vault.
#
# Added with build-repo-restructure: optional -ConsolePort <n> (Vite --port <n> --strictPort, probed alone) and optional
# -ConnectionString "<sql connection string>" (set as ConnectionStrings__<Name> environment variables for the Platform API,
# Runner and Credential Broker). Both leave the defaults (5000, 8443, 5173-5180, AgentPlatformDev) untouched when omitted,
# so a worktree can run beside the owner's services, e.g.
#   scripts\dev-services-up.ps1 -ApiPort 8800 -CredentialBrokerPort 8844 -ConsolePort 5190 `
#       -ConnectionString "Server=.\SRI;Database=AgentPlatformRestructure;Trusted_Connection=True;TrustServerCertificate=True;"
# Added with build-vault-secrets: optional -Vault (with -VaultAddress, -VaultToken) runs the three .NET hosts against the HashiCorp dev vault
# container instead of Development user secrets; see docs/local-development.md. Without it nothing changes.
# The window-state file and key folder live under this checkout's own scripts\ folder, so a worktree run only ever closes
# the windows that worktree started.

[CmdletBinding()]
param(
    # Native SQL Server instance to check for reachability before starting
    # anything - same default this repo's other dev tooling already uses.
    [string]$SqlInstance = ".\SRI",

    # Skip the solution-wide `dotnet build` - use when you've already built
    # (or are about to let a subagent/IDE build) and just want a fast restart.
    [switch]$SkipBuild,

    # Skip applying pending database migrations (and dev seed data) after the build. Added 2026-11-19 (owner: "update the start up
    # script to restart the services on master"): by default a restart now brings the database up to the checkout's migrations first,
    # so services started on a newer master never meet a database that is missing that master's tables.
    [switch]$SkipMigrations,

    # Also start the local .NET Aspire telemetry dashboard (docker compose profile "telemetry", UI on 18888) and point the
    # three .NET hosts at it over OTLP (localhost:4317, gRPC). Needs Docker Desktop running. Without this switch the hosts
    # export no telemetry, exactly as before. Added 2026-11-15 (owner request).
    [switch]$Telemetry,

    # The ONE API port (the Platform API: Gateway, Registry and Approvals routes). The Runner is told this address
    # (PlatformApi:BaseAddress) and the Console proxies /api to it (VITE_GATEWAY_URL), so overriding it here keeps all three in step.
    [int]$ApiPort = 5000,
    # The Credential Broker port; the Runner is told it (--CredentialBrokerBaseAddress), so a side-port run never
    # reaches the owner's Broker on 8443.
    [int]$CredentialBrokerPort = 8443,

    # Optional (side-port / worktree runs): pin the Console (Vite) to this port with --strictPort (it fails instead of
    # shifting to the next free port) and probe only it. Without it, Vite picks from 5173 and this script probes 5173-5180.
    [int]$ConsolePort = 0,

    # Optional (worktree runs against your own database): a full SQL connection string applied to the three .NET hosts as
    # ConnectionStrings__<Name> environment variables in each window (Gateway, WorkflowRegistry, ApprovalsHitl, Tenancy,
    # AgentRunner, DurableTaskSqlServer, CredentialBrokerDatabase, AgentRuntimeDatabase, AgentToolkitDatabase, AssetsDatabase).
    # Without it every host keeps the appsettings default (.\SRI / AgentPlatformDev), exactly as before.
    [string]$ConnectionString = "",

    # Optional (build-vault-secrets): read platform secrets (artifact and LLM key rings, the Runner key pair) from the HashiCorp Vault dev
    # container (docker compose --profile vault up -d vault-seam, then scripts\dev-vault-seed.ps1) instead of Development user secrets.
    # Sets Secrets__Provider=HashiCorp and the address and token in the three .NET hosts' windows ONLY; nothing leaks into this shell.
    # Without the switch no vault is configured and user secrets work exactly as before.
    [switch]$Vault,
    # The dev vault address and token used with -Vault (defaults match docker-compose.yml: host port AGENTPLATFORM_VAULT_PORT or 6200).
    [string]$VaultAddress = $(if ($env:AGENTPLATFORM_VAULT_PORT) { "http://127.0.0.1:$($env:AGENTPLATFORM_VAULT_PORT)" } else { "http://127.0.0.1:6200" }),
    [string]$VaultToken = "devonly-seam-root-token"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$windowStateFile = Join-Path $PSScriptRoot ".dev-services-windows.json"
# Development service-token key pair (git-ignored, never committed): generated by the Runner on first start.
$keyDir = Join-Path $PSScriptRoot ".logs\service-keys"
$publicKeyPath = Join-Path $keyDir "public.pem"

# Dev logins for the Credential Broker (git-ignored scripts\.logs\dev-logins.json); helper functions live in dev-logins.ps1.
. (Join-Path $PSScriptRoot "dev-logins.ps1")
$devLoginsFile = Join-Path $PSScriptRoot ".logs\dev-logins.json"
$labEnvFile = Join-Path $repoRoot "demo-lab\.local\demolab.env"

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
    # Legacy labels (Gateway, Registry, RegistryWorker, Approvals) stay so a state file written by an older version of this script is still cleaned up.
    foreach ($label in @('PlatformApi', 'Gateway', 'Registry', 'Console', 'Runner', 'RegistryWorker', 'Approvals', 'CredentialBroker')) {
        # Strict mode: a label this state file never recorded is skipped, not an error.
        $windowPid = if ($tracked.PSObject.Properties[$label]) { $tracked.$label } else { $null }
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

# Opens one service's PowerShell window with a title naming the service, so identical-looking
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
    $candidatePorts = if ($ConsolePort -gt 0) { @($ConsolePort) } else { 5173..5180 }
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
    Write-Warning "    Console dev server did not respond on any of $($candidatePorts -join ',') within $TimeoutSeconds seconds - check its own window."
    return $null
}

Write-Step "Checking out what will run"
# Shows the branch and commit these services are started from. The main checkout is meant to run master; a worktree runs its own branch.
Push-Location $repoRoot
try {
    $branch = (git rev-parse --abbrev-ref HEAD 2>$null)
    $commit = (git log -1 --format="%h %s" 2>$null)
    $isWorktree = ((git rev-parse --git-dir 2>$null) -ne (git rev-parse --git-common-dir 2>$null))
    Write-Host "    $branch at $commit"
    if (-not $isWorktree -and $branch -ne 'master') {
        Write-Warning "    The main checkout is on '$branch', not master. To run master: git checkout master (then re-run this script)."
    }
    $dirty = @(git status --porcelain --untracked-files=no 2>$null)
    if ($dirty.Count -gt 0) { Write-Host "    Note: $($dirty.Count) uncommitted change(s) in tracked files will run too." -ForegroundColor Yellow }
} finally {
    Pop-Location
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

Write-Step "Stopping any stale Platform API/Console instances"
Stop-ProcessOnPort -Port $ApiPort -Label "Platform API"
# The Console dev server's port is dynamic (Vite picks the next free one from 5173 if taken), so
# unlike the Platform API there's no fixed port to target here on a first run - only once a previous
# run recorded which one it actually landed on (closing the window above never kills this process;
# Windows doesn't cascade Stop-Process to children).
if ($previousState -and $previousState.ConsolePort) {
    Stop-ProcessOnPort -Port $previousState.ConsolePort -Label "Console"
}
Stop-ProcessOnPort -Port $CredentialBrokerPort -Label "Credential Broker"
# (The Runner has no port; Close-TrackedWindows above already ended its tree.)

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

# Pending migrations (and the idempotent dev seed) for the database these services use: -ConnectionString when given, otherwise
# AgentPlatformDev on -SqlInstance. DbUp applies only scripts not yet in its journal, so a re-run with nothing new is a no-op.
if (-not $SkipMigrations) {
    $migrationConnection = if ($ConnectionString) { $ConnectionString } else { "Server=$SqlInstance;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;" }
    $migrationDb = if ($migrationConnection -match 'Database=([^;]+)') { $Matches[1] } else { '(database from the connection string)' }
    Write-Step "Applying pending migrations to $migrationDb"
    Push-Location $repoRoot
    try {
        $migrationArgs = @('run', '--project', 'src/DataModel/AgentPlatform.DataModel.Migrations')
        if (-not $SkipBuild) { $migrationArgs += '--no-build' }
        $migrationArgs += @('--', '--seed', '--connection-string', $migrationConnection)
        # PowerShell 5.1 turns a native tool's stderr lines into errors, which "Stop" would make fatal; judge by the exit code instead.
        $savedPreference = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try { $migrationOutput = & dotnet @migrationArgs 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $savedPreference }
        if ($LASTEXITCODE -ne 0) {
            $migrationOutput | Select-Object -Last 15 | ForEach-Object { Write-Host "    $_" }
            throw "Migrations failed for $migrationDb - see the output above. Fix it, or re-run with -SkipMigrations to start the services anyway."
        }
        $applied = @($migrationOutput | Where-Object { $_ -match "Executing Database Server script '.*Scripts\.Schema\.([^']+)'" } | ForEach-Object { $Matches[1] })
        if ($applied.Count -gt 0) {
            Write-Host "    Applied: $($applied -join ', ')" -ForegroundColor Green
        } else {
            Write-Host "    Up to date." -ForegroundColor Green
        }
    } finally {
        Pop-Location
    }
} else {
    Write-Host "    Migrations skipped (-SkipMigrations)." -ForegroundColor Yellow
}

# Optional local telemetry (-Telemetry): start the Aspire dashboard and hand each .NET host the OTLP settings through its
# own window's environment, so nothing leaks into this shell and a plain re-run (without the switch) exports nothing.
$telemetryEnv = ""
# Optional database override (-ConnectionString), prepended to each .NET host's window command like the telemetry settings.
if ($ConnectionString) {
    $escaped = $ConnectionString.Replace("'", "''")
    foreach ($name in @('Gateway', 'WorkflowRegistry', 'ApprovalsHitl', 'Tenancy', 'AgentRunner', 'DurableTaskSqlServer', 'CredentialBrokerDatabase', 'AgentRuntimeDatabase', 'AgentToolkitDatabase', 'AssetsDatabase')) {
        $telemetryEnv += "`$env:ConnectionStrings__$name = '$escaped'; "
    }
}
# Optional dev vault (-Vault): the seam settings go into each .NET host's window environment only. The Development static token is
# accepted only in the Development environment, which these windows set.
if ($Vault) {
    Write-Step "Using the HashiCorp dev vault at $VaultAddress (Secrets:Provider=HashiCorp)"
    try {
        Invoke-WebRequest -Uri "$VaultAddress/v1/sys/health?standbyok=true" -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop | Out-Null
    } catch {
        throw "-Vault needs the dev vault at $VaultAddress. Start it: docker compose --profile vault up -d vault-seam ; then scripts\dev-vault-seed.ps1"
    }
    # The dev vault keeps everything in memory: after the container restarts the key rings are gone and the hosts would refuse to start.
    try {
        Invoke-RestMethod -Uri "$VaultAddress/v1/secret/data/agentplatform/llm/provider-kek-ring" -Headers @{ 'X-Vault-Token' = $VaultToken } -TimeoutSec 5 -ErrorAction Stop | Out-Null
    } catch {
        throw "The dev vault at $VaultAddress has no platform secrets (it restarts empty). Run scripts\dev-vault-seed.ps1, then scripts\dev-vault-import-user-secrets.ps1, then re-run this script."
    }
    $telemetryEnv += "`$env:Secrets__Provider = 'HashiCorp'; `$env:Secrets__HashiCorp__Address = '$($VaultAddress.Replace("'", "''"))'; `$env:Secrets__HashiCorp__AuthMethod = 'Token'; `$env:Secrets__HashiCorp__Token = '$($VaultToken.Replace("'", "''"))'; "
}
if ($Telemetry) {
    Write-Step "Starting the telemetry dashboard (.NET Aspire, http://localhost:18888)"
    & docker info *> $null
    if ($LASTEXITCODE -ne 0) {
        throw "-Telemetry needs Docker Desktop running (docker info failed). Start Docker Desktop, or run without -Telemetry."
    }
    Push-Location $repoRoot
    try {
        docker compose --profile telemetry up -d otel-dashboard
        if ($LASTEXITCODE -ne 0) {
            throw "docker compose could not start the telemetry dashboard - see the output above."
        }
    } finally {
        Pop-Location
    }
    $telemetryEnv += "`$env:Observability__Exporter = 'Otlp'; `$env:Observability__Otlp__Endpoint = 'http://localhost:4317'; `$env:Observability__Otlp__Protocol = 'grpc'; "
    Write-Host "    Dashboard started; the hosts will export traces and metrics to it." -ForegroundColor Green
}

# Browser engine (build-browser-engine): enabled for the Development Runner ONLY when the version-locked Chromium is installed in the git-ignored .browsers folder
# (scripts/install-browsers.ps1, run by dev-up). The settings go into the Runner window's environment only; Production configuration keeps the engine off.
$browsersPath = Join-Path $repoRoot '.browsers'
if (Get-ChildItem -Path $browsersPath -Directory -Filter 'chromium*' -ErrorAction SilentlyContinue) {
    $telemetryEnv += "`$env:BrowserEngine__Enabled = 'true'; `$env:BrowserEngine__BrowsersPath = '$($browsersPath.Replace("'", "''"))'; "
} else {
    Write-Host "    Browser engine stays disabled: no Chromium in $browsersPath (run scripts/install-browsers.ps1)." -ForegroundColor Yellow
}

Write-Step "Starting the Agent Runner Worker (executes dispatched runs; no HTTP port)"
# The Runner generates its service-token key pair into $keyDir on first start (Development only, git-ignored) and the Platform API
# reads only the public half from there. The Runner is started FIRST so the pair exists before the API needs it. ServedEnvironment defaults to Dev, matching the Gateway's Gateway:Environment - both must agree or
# a run is queued for an environment the worker will not serve.
# build-project-connections revision 3: the Runner shows the vault entry name in the plain "login is not in the vault yet" message, in the same form the Broker's backend reads (DynamicRole with -Vault).
$runnerLoginEnv = if ($Vault) { "`$env:CredentialLogins__VaultEntryForm = 'DynamicRole'; " } else { "" }
$runnerWindow = Start-ServiceWindow -Title "Agent Runner Worker" -Command "cd '$repoRoot'; $telemetryEnv${runnerLoginEnv}`$env:DOTNET_ENVIRONMENT = 'Development'; `$env:ASPNETCORE_ENVIRONMENT = 'Development'; dotnet run --project src/AgentRunner/AgentPlatform.AgentRunner.Worker/AgentPlatform.AgentRunner.Worker.csproj --no-build -- --PlatformApi:BaseAddress=http://localhost:$ApiPort --CredentialBrokerBaseAddress=http://localhost:$CredentialBrokerPort --ServiceAuth:DevKeyDirectory='$keyDir'"

Write-Step "Waiting for the Runner to provide its service public key ($publicKeyPath)"
# The Runner (Development only) writes private.pem and then public.pem on first start; the Platform API refuses to start
# without the public key. Only the public half is handed to the Platform API (by path); no private or symmetric service
# key is ever placed in its environment.
if ($Vault) {
    # With the vault the pair lives in it (service-auth/runner-*-key): the Platform API gets the public half from the vault, so there is no file to wait for.
    Write-Host "    Skipped (-Vault): the Runner key pair comes from the vault." -ForegroundColor Yellow
} else {
    $keyDeadline = (Get-Date).AddSeconds(180)
    while (-not (Test-Path $publicKeyPath) -and (Get-Date) -lt $keyDeadline) {
        Start-Sleep -Seconds 1
    }
    if (-not (Test-Path $publicKeyPath)) {
        throw "The Runner did not create $publicKeyPath within 180 seconds - check the Agent Runner Worker window for the real error."
    }
    Write-Host "    Public key present." -ForegroundColor Green
}
$publicKeyEnv = if ($Vault) { "" } else { "`$env:ServiceAuth__PublicKeyPath = '$publicKeyPath'; " }

Write-Step "Starting the Platform API (http://localhost:$ApiPort): Gateway + Registry + Approvals routes, trigger scheduler, SLA escalations"
# The configuration-key override, not --urls: the Platform API's appsettings.json sets the Kestrel endpoint, and --urls
# has no effect against that.
# build-project-connections revision 3 (owner, 2026-11-26): logins come only from the vault. The Platform API no longer writes a login (CredentialLogins:Store is obsolete and is not set here); a person adds a
# Development login with scripts\dev-add-vault-login.ps1, which writes the SAME git-ignored dev-logins file the Credential Broker reads. The Platform API only needs the form of the entry name it shows people
# (CredentialLogins__VaultEntryForm), which must match the Broker's backend: DynamicRole with -Vault (HashiCorp database roles), Static otherwise (the Development file store).
$apiLoginEnv = if ($Vault) { "`$env:CredentialLogins__VaultEntryForm = 'DynamicRole'; " } else { "" }
$apiWindow = Start-ServiceWindow -Title "Platform API :$ApiPort" -Command "cd '$repoRoot'; $telemetryEnv`$env:ASPNETCORE_ENVIRONMENT = 'Development'; ${publicKeyEnv}${apiLoginEnv}dotnet run --project src/PlatformApi/AgentPlatform.PlatformApi/AgentPlatform.PlatformApi.csproj --no-build -- --Kestrel:Endpoints:Http:Url=http://localhost:$ApiPort"

Write-Step "Starting the Console (Studio UI) dev server"
# Runs Vite directly rather than `npm run dev`: npm overwrites the window title with its own command
# line while it runs, which would undo the name. "dev" in package.json is just `vite`, so nothing is lost.
$consoleArgs = if ($ConsolePort -gt 0) { " --port $ConsolePort --strictPort" } else { "" }
$consoleWindow = Start-ServiceWindow -Title "Console (Studio UI)" -Command "cd '$repoRoot\frontend\console'; `$env:VITE_GATEWAY_URL = 'http://localhost:$ApiPort'; node node_modules/vite/bin/vite.js$consoleArgs"

Write-Step "Starting the Credential Broker (http://localhost:$CredentialBrokerPort)"
# The configuration-key override, not --urls: the Broker's appsettings.json sets the Kestrel endpoint,
# and --urls has no effect against that.
# build-connector-credentials: the Broker authenticates every caller with the Runner's service token, so it is given the Runner's PUBLIC key
# (the same public.pem the Platform API reads; with -Vault the key comes from the Broker's own vault path instead).
# Dev logins (not with -Vault, where SQL logins come from HashiCorp database roles): the Broker window itself reads scripts\.logs\dev-logins.json and sets the
# Secrets__Development__credentials/... variables in ITS OWN environment, so no password is on a command line or left in this shell.
$devLoginsEnv = ""
if (-not $Vault) {
    $loginsCreated = New-DevLoginsFile -Path $devLoginsFile -LabEnvPath $labEnvFile
    if ($loginsCreated -eq 'seeded') { Write-Host "    Created $devLoginsFile with the demo lab reader (tenant 1111..., scope db-read)." -ForegroundColor Green }
    elseif ($loginsCreated -eq 'empty') { Write-Host "    Created an empty $devLoginsFile. Start the demo lab (scripts\demo-lab-up.ps1) and delete the file to seed the lab login, or add rows by hand (see docs/local-development.md)." -ForegroundColor Yellow }
    $loginCount = @(Get-DevLoginRows -Path $devLoginsFile).Count
    Write-Host "    $loginCount dev login(s) loaded for the Broker." -ForegroundColor Green
    if ($loginCount -eq 0) {
        Write-Host "    NOTE: the Broker starts with ZERO dev logins, so every credential request fails closed until one is stored. Add a login in the Console (Connections, Sign-in step), or start the demo lab (scripts\demo-lab-up.ps1), delete $devLoginsFile and rerun this script, or add a row to that file by hand. The Broker picks up a new row without a restart." -ForegroundColor Yellow
    }
    # build-browser-connection-wizard A5: the Broker always uses the Development secret store here and re-reads the file by name when it changes (Secrets__Development__CredentialsFile), so a login
    # added in the Console is used by the next test or run with no restart. Import-DevLogins still sets the per-row variables (the file wins when both name a login).
    $devLoginsEnv = "`$env:Secrets__Provider = 'Development'; `$env:Secrets__Development__CredentialsFile = '$devLoginsFile'; . '$PSScriptRoot\dev-logins.ps1'; `$null = Import-DevLogins -Path '$devLoginsFile'; "
} else {
    Write-Host "    -Vault: no dev logins injected; SQL logins come from the vault's database roles (t<tenant>_relational_<scope>)." -ForegroundColor Yellow
}
$credentialBrokerWindow = Start-ServiceWindow -Title "Credential Broker :$CredentialBrokerPort" -Command "cd '$repoRoot'; $telemetryEnv`$env:ASPNETCORE_ENVIRONMENT = 'Development'; ${publicKeyEnv}${devLoginsEnv}dotnet run --project src/CredentialBroker/AgentPlatform.CredentialBroker.Api/AgentPlatform.CredentialBroker.Api.csproj --no-build -- --Kestrel:Endpoints:Http:Url=http://localhost:$CredentialBrokerPort"

Write-Step "Waiting for the HTTP services to come up"
Wait-ForHttp -Url "http://localhost:$ApiPort/health" -Label "Platform API" | Out-Null
# Same: any HTTP answer proves it is listening.
Wait-ForHttp -Url "http://localhost:$CredentialBrokerPort/" -Label "Credential Broker" | Out-Null
Write-Host "    The Runner Worker has no port to probe - check its own window for 'Application started'." -ForegroundColor Yellow
$consoleUpPort = Wait-ForConsole

# Record this run's window PIDs (and the Console's actual port, which is only known now) so the
# NEXT run can close these exact windows and free this exact port - see Close-TrackedWindows and
# this file's own header, steps 2-3.
@{
    PlatformApi      = $apiWindow.Id
    Console          = $consoleWindow.Id
    Runner           = $runnerWindow.Id
    CredentialBroker = $credentialBrokerWindow.Id
    ConsolePort      = $consoleUpPort
} | ConvertTo-Json | Set-Content -Path $windowStateFile -Encoding utf8

Write-Host ""
Write-Host "Done. Four windows are now running (three .NET processes plus the Console):" -ForegroundColor Green
Write-Host "  Platform API     : http://localhost:$ApiPort  (Gateway, Registry and Approvals routes; trigger scheduler and SLA escalations run inside it)"
Write-Host "  Credential Broker: http://localhost:$CredentialBrokerPort"
Write-Host "  Runner Worker    : background window (no port)"
if ($Telemetry) {
    Write-Host "  Telemetry        : http://localhost:18888  (Aspire dashboard; stop it with: docker compose --profile telemetry down)"
}
if ($consoleUpPort) {
    Write-Host "  Console  : http://localhost:$consoleUpPort"
} else {
    Write-Host "  Console  : check its own window for the port Vite picked"
}
Write-Host ""
Write-Host "Re-run this script (.\scripts\dev-services-up.ps1) any time after making a change -" -ForegroundColor Yellow
Write-Host "it closes these windows (and their process trees) and frees their ports first, so you're always looking at" -ForegroundColor Yellow
Write-Host "fresh windows running your latest code, never a pile of stale ones." -ForegroundColor Yellow
