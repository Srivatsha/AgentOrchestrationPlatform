#!/usr/bin/env bash
# dev-up.sh: Bash equivalent of scripts/dev-up.ps1 - see that file's header
# comment for the full rationale (why this script exists, why it lives under
# scripts/, what "idempotent" means here). This version is for contributors
# on macOS/Linux, or a CI runner that needs the same stack (ubuntu-latest, as
# .github/workflows/ci.yml uses, has no native SQL Server, so it always takes
# the docker-compose branch below).
#
# Kept as a genuine parallel implementation, not a wrapper that shells out to
# PowerShell - `pwsh` isn't guaranteed present on a Linux contributor's
# machine or on ubuntu-latest without an extra setup step, and this script's
# logic is short enough that duplicating it directly is clearer than adding
# that dependency.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SQL_INSTANCE="${SQL_INSTANCE:-.\\SRI}"
FORCE_COMPOSE_SQL="${FORCE_COMPOSE_SQL:-false}"

step() { echo -e "\033[36m==> $1\033[0m"; }

sql_instance_reachable() {
    # sqlcmd is a Windows-only concept for the native .\SRI instance this
    # script's Windows contributors have - on Linux/macOS/CI there is no
    # native instance to check for, so this always reports "not reachable"
    # and the docker-compose sqlserver service is used, matching this
    # script's primary real-world use (CI, and non-Windows contributors).
    if ! command -v sqlcmd >/dev/null 2>&1; then
        return 1
    fi
    sqlcmd -S "$SQL_INSTANCE" -E -Q "SELECT 1" -C -b >/dev/null 2>&1
}

step "Checking for a reachable local SQL Server instance ($SQL_INSTANCE)"
if [ "$FORCE_COMPOSE_SQL" != "true" ] && sql_instance_reachable; then
    echo "    Found native SQL Server at $SQL_INSTANCE - skipping docker-compose's sqlserver service."
    COMPOSE_SERVICES=(vault)
    USE_NATIVE_SQL=true
else
    echo "    No native SQL Server found (or FORCE_COMPOSE_SQL=true) - docker-compose will provide one on localhost,1433."
    COMPOSE_SERVICES=(sqlserver vault)
    USE_NATIVE_SQL=false
fi

step "Starting docker-compose services: ${COMPOSE_SERVICES[*]}"
(cd "$REPO_ROOT" && docker compose up -d "${COMPOSE_SERVICES[@]}") || {
    echo "docker compose up failed. Is the Docker daemon running?" >&2
    exit 1
}

step "Waiting for Vault's health endpoint (http://localhost:8200/v1/sys/health)"
VAULT_READY=false
for _ in $(seq 1 30); do
    if curl -fsS "http://localhost:8200/v1/sys/health?standbyok=true" >/dev/null 2>&1; then
        VAULT_READY=true
        break
    fi
    sleep 2
done
if [ "$VAULT_READY" != "true" ]; then
    echo "Vault did not become healthy within 60 seconds. Check 'docker compose logs vault'." >&2
    exit 1
fi
echo "    Vault is up (dev-mode root token: devonly-root-token - see docker-compose.yml)."

step "Applying schema migrations and dev-fixture seed data"
MIGRATIONS_PROJECT="$REPO_ROOT/src/DataModel/AgentPlatform.DataModel.Migrations"
if [ "$USE_NATIVE_SQL" != "true" ]; then
    export AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING='Server=localhost,1433;Database=AgentPlatformDev;User Id=sa;Password=DevOnly_Passw0rd!;TrustServerCertificate=True;'
fi
(cd "$REPO_ROOT" && dotnet run --project "$MIGRATIONS_PROJECT" -- --seed)
unset AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING

# Browser engine (build-browser-engine): install the version-locked Chromium into the git-ignored .browsers folder. Idempotent (skips when present); a failure
# only warns so an offline machine still gets the rest. SKIP_BROWSERS=true skips it; offline: scripts/install-browsers.sh --from <folder>.
if [ "${SKIP_BROWSERS:-false}" != "true" ]; then
    step "Installing the Browser engine's Chromium (idempotent; .browsers folder)"
    if ! "$REPO_ROOT/scripts/install-browsers.sh"; then
        echo "    WARNING: the browser install failed; the Browser engine stays disabled until you run scripts/install-browsers.sh (offline: --from <folder>)." >&2
    fi
fi

echo ""
echo "Local dev stack is up:"
if [ "$USE_NATIVE_SQL" = "true" ]; then
    echo "  SQL Server : $SQL_INSTANCE"
else
    echo "  SQL Server : localhost,1433 (sa / DevOnly_Passw0rd!)"
fi
echo "  Vault      : http://localhost:8200 (dev root token: devonly-root-token)"
echo "  Dev data   : dev tenant/user + ConnectorRegistry rows seeded (see src/DataModel/AgentPlatform.DataModel.Migrations/Scripts/DevSeed)"
echo ""
echo "Next: run the walking skeleton's Runner and WebApi (dotnet run --project src/Skeleton/AgentPlatform.Skeleton.Runner"
echo "and src/Skeleton/AgentPlatform.Skeleton.WebApi) - see docs/local-development.md for the full walkthrough."
