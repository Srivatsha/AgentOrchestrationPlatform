#!/usr/bin/env bash
# File: install-browsers.sh
# Linux/macOS twin of scripts/install-browsers.ps1 (build-browser-engine, BE-C39, BE-C45, BE-C46). Installs ONLY Chromium, version-locked to the exact
# Microsoft.Playwright package in src/BrowserEngine/AgentPlatform.BrowserEngine.Playwright (the package carries the matching driver, so the browser revision cannot
# drift from the pinned library). Browsers are NEVER downloaded at run time: this runs in the dev scripts, CI and the container build.
#
# Usage:   scripts/install-browsers.sh [--path <folder>] [--from <folder>] [--force] [--with-deps] [--driver <dir>]
#   --path <folder>   where the browsers go (default: <repo>/.browsers, git-ignored; or PLAYWRIGHT_BROWSERS_PATH when set).
#                     Set BrowserEngine:BrowsersPath (or PLAYWRIGHT_BROWSERS_PATH) to the same folder when running the Runner.
#   --from <folder>   OFFLINE install: copy a pre-downloaded browsers folder (one that holds chromium-*) instead of downloading. No network is used.
#   --force           reinstall even when a chromium-* folder is already present (default: skip when present, so re-runs are cheap).
#   --with-deps       also install the OS libraries Chromium needs (apt; needs root). Used by the container build, not by developers.
#   --driver <dir>    use an already published .playwright driver folder (container build) instead of building the adapter project.
# Enterprise networks: export PLAYWRIGHT_DOWNLOAD_HOST=https://your-internal-mirror before this step (this step only; the Runner never downloads).
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BROWSERS_PATH="${PLAYWRIGHT_BROWSERS_PATH:-$REPO_ROOT/.browsers}"
FROM=""
FORCE=false
WITH_DEPS=false
DRIVER=""

while [ $# -gt 0 ]; do
    case "$1" in
        --path) BROWSERS_PATH="$2"; shift 2 ;;
        --from) FROM="$2"; shift 2 ;;
        --force) FORCE=true; shift ;;
        --with-deps) WITH_DEPS=true; shift ;;
        --driver) DRIVER="$2"; shift 2 ;;
        *) echo "Unknown argument: $1 (see the header of this script)" >&2; exit 2 ;;
    esac
done

# has_chromium: true when the browsers folder already holds a Chromium install.
has_chromium() {
    [ -d "$BROWSERS_PATH" ] && ls -d "$BROWSERS_PATH"/chromium* > /dev/null 2>&1
}

mkdir -p "$BROWSERS_PATH"
BROWSERS_PATH="$(cd "$BROWSERS_PATH" && pwd)"

if has_chromium && [ "$FORCE" != "true" ]; then
    echo "Chromium is already installed in $BROWSERS_PATH (use --force to reinstall)."
    exit 0
fi

# Offline route: copy the pre-downloaded folder; nothing is fetched.
if [ -n "$FROM" ]; then
    if ! ls -d "$FROM"/chromium* > /dev/null 2>&1; then
        echo "The folder $FROM holds no chromium-* directory." >&2
        exit 1
    fi
    cp -R "$FROM"/. "$BROWSERS_PATH"/
    echo "Chromium copied from $FROM into $BROWSERS_PATH (offline install)."
    exit 0
fi

# Online (or internal mirror) route: drive the pinned package's own CLI so the browser revision matches the library.
if [ -z "$DRIVER" ]; then
    PROJECT="$REPO_ROOT/src/BrowserEngine/AgentPlatform.BrowserEngine.Playwright"
    export MSBUILDDISABLENODEREUSE=1
    dotnet build "$PROJECT" -c Debug -nodeReuse:false
    DRIVER="$PROJECT/bin/Debug/net8.0/.playwright"
fi

case "$(uname -m)" in
    aarch64|arm64) NODE_DIR="linux-arm64" ;;
    *) NODE_DIR="linux-x64" ;;
esac
if [ "$(uname -s)" = "Darwin" ]; then
    NODE_DIR="darwin-x64"
    [ "$(uname -m)" = "arm64" ] && NODE_DIR="darwin-arm64"
fi
NODE="$DRIVER/node/$NODE_DIR/node"
CLI="$DRIVER/package/cli.js"
if [ -f "$NODE" ] && [ ! -x "$NODE" ]; then
    chmod +x "$NODE" || true   # a published copy may have lost the execute bit
fi
if [ ! -x "$NODE" ] || [ ! -f "$CLI" ]; then
    echo "The Playwright driver was not found under $DRIVER." >&2
    exit 1
fi

export PLAYWRIGHT_BROWSERS_PATH="$BROWSERS_PATH"
if [ "$WITH_DEPS" = "true" ]; then
    "$NODE" "$CLI" install --with-deps chromium
else
    "$NODE" "$CLI" install chromium
fi
echo "Chromium installed in $BROWSERS_PATH"
