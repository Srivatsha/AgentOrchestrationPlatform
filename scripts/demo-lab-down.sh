#!/usr/bin/env bash
# File: demo-lab-down.sh. Thin Git Bash / pwsh wrapper around scripts/demo-lab-down.ps1 (the lab scripts are PowerShell).
# Passes all arguments through, for example: scripts/demo-lab-down.sh -RemoveData -DropDatabase. DEVELOPMENT ONLY.
# Steps: find pwsh (preferred) or Windows PowerShell, resolve the script folder, run the .ps1.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if command -v pwsh >/dev/null 2>&1; then ps=pwsh; else ps=powershell.exe; fi
exec "$ps" -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$here/demo-lab-down.ps1" 2>/dev/null || echo "$here/demo-lab-down.ps1")" "$@"
