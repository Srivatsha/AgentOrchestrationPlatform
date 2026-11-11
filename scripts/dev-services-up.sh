#!/usr/bin/env bash
# dev-services-up.sh: Bash equivalent of scripts/dev-services-up.ps1 - see
# that file's header comment for the full rationale. Restarts the three
# application-level services used to validate Workflow Studio/Console
# changes end to end: the Web API Gateway, the Workflow Registry API, and
# the Console (Studio UI) Vite dev server. A sibling of dev-up.sh (infra +
# migrations only), not a replacement for it.
#
# Unlike the PowerShell version, there is no portable "open a new terminal
# window" primitive on macOS/Linux, so each service is started with `nohup`
# into its own log file under scripts/.logs/ instead - printed at the end so
# you know where to tail them.
#
# Added 2026-11-03: also starts the Agent Runner Worker (executes dispatched
# runs), the Workflow Registry Worker (fires scheduled triggers) and the
# Approvals API (port 5299, where approval.human nodes create their tasks).
# See the PowerShell sibling's header for why. Workers have no port, so their
# PIDs are recorded in scripts/.logs/*.pid and stopped from there on re-run -
# never by process name.
#
# Added 2026-11-05: also starts the Credential Broker (port 8443), which toolkit.http and
# notify.webhook nodes check out a lease from. It needs no Vault or Docker: its default secret
# backend is in memory.
set -uo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SQL_INSTANCE="${SQL_INSTANCE:-.\\SRI}"
GATEWAY_PORT="${GATEWAY_PORT:-5000}"
REGISTRY_PORT="${REGISTRY_PORT:-5130}"
APPROVALS_PORT="${APPROVALS_PORT:-5299}"
CREDENTIAL_BROKER_PORT="${CREDENTIAL_BROKER_PORT:-8443}"
SKIP_BUILD="${SKIP_BUILD:-false}"
LOG_DIR="$REPO_ROOT/scripts/.logs"
mkdir -p "$LOG_DIR"

step() { echo -e "\033[36m==> $1\033[0m"; }

sql_instance_reachable() {
    command -v sqlcmd >/dev/null 2>&1 && sqlcmd -S "$SQL_INSTANCE" -E -Q "SELECT 1" -C -b >/dev/null 2>&1
}

stop_process_on_port() {
    local port="$1" label="$2"
    local pids
    pids="$(lsof -ti tcp:"$port" 2>/dev/null || true)"
    if [ -n "$pids" ]; then
        echo "    Stopping stale $label process on port $port (PID(s): $pids)"
        kill -9 $pids 2>/dev/null || true
    fi
}

# Stops a background service recorded by start_background, if its PID file exists and the PID is alive.
stop_recorded() {
    local name="$1" pidfile="$LOG_DIR/$1.pid"
    if [ -f "$pidfile" ]; then
        local pid
        pid="$(cat "$pidfile")"
        if kill -0 "$pid" 2>/dev/null; then
            echo "    Stopping previous $name (PID $pid)"
            pkill -P "$pid" 2>/dev/null || true
            kill "$pid" 2>/dev/null || true
        fi
        rm -f "$pidfile"
    fi
}

wait_for_http() {
    local url="$1" label="$2" timeout="${3:-60}"
    local waited=0
    while [ "$waited" -lt "$timeout" ]; do
        if curl -fsS -o /dev/null "$url" 2>/dev/null; then
            echo "    $label is up."
            return 0
        fi
        # curl's exit code for a real HTTP error status (4xx/5xx) is non-zero with -f,
        # but the TCP connection itself succeeding is still "the server is up" - check that too.
        if curl -s -o /dev/null "$url" 2>/dev/null; then
            echo "    $label is up (returned an HTTP error status, but is answering)."
            return 0
        fi
        sleep 1
        waited=$((waited + 1))
    done
    echo "    WARNING: $label did not respond within ${timeout}s - check $LOG_DIR/."
    return 1
}

step "Checking SQL Server reachability ($SQL_INSTANCE)"
if sql_instance_reachable; then
    echo "    Reachable."
else
    echo "    WARNING: could not reach $SQL_INSTANCE - if that's wrong, run scripts/dev-up.sh first. Continuing anyway."
fi

step "Stopping any stale Gateway/Registry instances"
stop_process_on_port "$GATEWAY_PORT" "Gateway"
stop_process_on_port "$REGISTRY_PORT" "Registry"
stop_process_on_port "$APPROVALS_PORT" "Approvals API"
stop_process_on_port "$CREDENTIAL_BROKER_PORT" "Credential Broker"
stop_recorded runner
stop_recorded registry-worker

if [ "$SKIP_BUILD" != "true" ]; then
    step "Building the solution"
    # -nodeReuse:false: do not leave idle MSBuild worker processes holding memory after the build.
    (cd "$REPO_ROOT" && dotnet build AgentOrchestrationPlatform.sln -v quiet -nodeReuse:false) || {
        echo "dotnet build failed - fix the compile error above before starting services." >&2
        exit 1
    }
    echo "    Build succeeded."
else
    echo "    Skipped (SKIP_BUILD=true)."
fi

step "Starting the Web API Gateway (http://localhost:$GATEWAY_PORT)"
(cd "$REPO_ROOT" && ASPNETCORE_ENVIRONMENT=Development nohup dotnet run \
    --project src/AgentPlatform.WebApiGateway.Api/AgentPlatform.WebApiGateway.Api.csproj \
    --urls "http://localhost:$GATEWAY_PORT" --no-build > "$LOG_DIR/gateway.log" 2>&1 &)

step "Starting the Workflow Registry API (http://localhost:$REGISTRY_PORT)"
(cd "$REPO_ROOT" && ASPNETCORE_ENVIRONMENT=Development nohup dotnet run \
    --project src/AgentPlatform.WorkflowRegistry.Api/AgentPlatform.WorkflowRegistry.Api.csproj \
    --urls "http://localhost:$REGISTRY_PORT" --no-build > "$LOG_DIR/registry.log" 2>&1 &)

step "Starting the Approvals API (http://localhost:$APPROVALS_PORT)"
(cd "$REPO_ROOT" && ASPNETCORE_ENVIRONMENT=Development nohup dotnet run     --project src/AgentPlatform.ApprovalsHitl.Api/AgentPlatform.ApprovalsHitl.Api.csproj     --urls "http://localhost:$APPROVALS_PORT" --no-build > "$LOG_DIR/approvals.log" 2>&1 & echo $! > "$LOG_DIR/approvals.pid")

step "Starting the Credential Broker (http://localhost:$CREDENTIAL_BROKER_PORT)"
(cd "$REPO_ROOT" && ASPNETCORE_ENVIRONMENT=Development nohup dotnet run --project src/AgentPlatform.CredentialBroker.Api/AgentPlatform.CredentialBroker.Api.csproj --no-build -- --Kestrel:Endpoints:Http:Url="http://localhost:$CREDENTIAL_BROKER_PORT" > "$LOG_DIR/credential-broker.log" 2>&1 &)

step "Starting the Agent Runner Worker (no HTTP port)"
(cd "$REPO_ROOT" && DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development nohup dotnet run     --project src/AgentPlatform.AgentRunner.Worker/AgentPlatform.AgentRunner.Worker.csproj     --no-build > "$LOG_DIR/runner.log" 2>&1 & echo $! > "$LOG_DIR/runner.pid")

step "Starting the Workflow Registry Worker (scheduled triggers; no HTTP port)"
(cd "$REPO_ROOT" && DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development nohup dotnet run     --project src/AgentPlatform.WorkflowRegistry.Worker/AgentPlatform.WorkflowRegistry.Worker.csproj     --no-build > "$LOG_DIR/registry-worker.log" 2>&1 & echo $! > "$LOG_DIR/registry-worker.pid")

step "Starting the Console (Studio UI) dev server"
(cd "$REPO_ROOT/frontend/console" && nohup npm run dev > "$LOG_DIR/console.log" 2>&1 &)

step "Waiting for all three to come up"
wait_for_http "http://localhost:$GATEWAY_PORT/health" "Gateway" || true
wait_for_http "http://localhost:$REGISTRY_PORT/health" "Registry" || true
echo "    Console dev server: check $LOG_DIR/console.log for the port Vite picked (5173, or the next free one)."

echo ""
wait_for_http "http://localhost:$APPROVALS_PORT/" "Approvals API" || true
wait_for_http "http://localhost:$CREDENTIAL_BROKER_PORT/" "Credential Broker" || true
echo "    Runner and Registry workers have no port: check $LOG_DIR/runner.log and registry-worker.log."

echo ""
echo "Done. Logs: $LOG_DIR/{gateway,registry,approvals,credential-broker,runner,registry-worker,console}.log"
echo "Re-run this script any time after making a change - it stops any stale instance first."
