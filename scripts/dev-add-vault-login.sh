#!/usr/bin/env bash
# dev-add-vault-login.sh: DEVELOPMENT ONLY (build-project-connections revision 3, SE-R08). The bash twin of dev-add-vault-login.ps1: adds or replaces ONE login in the Development "vault" file
# scripts/.logs/dev-logins.json that the local Credential Broker reads, so a developer can play the vault team after the Console shows the entry name and the field names.
#
#   scripts/dev-add-vault-login.sh credentials/<tenant id>/<target type>/<scope name>
#
# Rules: NO argument carries a value (the only argument is the entry name); the username and the password come from the prompts only (the password with `read -s`, no echo; piped input supplies one
# line each); it refuses when ASPNETCORE_ENVIRONMENT or DOTNET_ENVIRONMENT is set to anything but Development; it only writes under scripts/.logs (the full path is resolved and links are refused);
# the tenant must be a GUID and the target type and scope each ONE name segment (ASCII letters, digits and inner hyphens, at most 40 characters); it never prints a value; the file edit is done by node
# with the values passed on STDIN (never argv, never the environment), atomically under the <file>.lock convention. An existing file that is not valid JSON is never overwritten.

set -euo pipefail

fail() { echo "dev-add-vault-login: $1" >&2; exit 1; }

for name in ASPNETCORE_ENVIRONMENT DOTNET_ENVIRONMENT; do
  value="${!name-}"
  if [ -n "$value" ] && [ "$value" != "Development" ]; then
    fail "refused: $name is set to something other than Development. This script writes a plain text login file and runs in Development only."
  fi
done

[ "$#" -eq 1 ] || fail "usage: dev-add-vault-login.sh credentials/<tenant id>/<target type>/<scope name>"
entry="$1"
if ! [[ "$entry" =~ ^credentials/([0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})/([^/]+)/([^/]+)$ ]]; then
  fail "the entry name must look like credentials/<tenant id>/<target type>/<scope name>."
fi
tenant="${BASH_REMATCH[1]}"; target="${BASH_REMATCH[2]}"; scope="${BASH_REMATCH[3]}"
segment='^[A-Za-z0-9]([A-Za-z0-9-]{0,38}[A-Za-z0-9])?$'
LC_ALL=C
[[ "$target" =~ $segment ]] || fail "the target type must be one name segment of letters, digits and inner hyphens (at most 40 characters)."
[[ "$scope" =~ $segment ]] || fail "the scope name must be one name segment of letters, digits and inner hyphens (at most 40 characters)."
tenant="$(echo "$tenant" | tr 'A-F' 'a-f')"; kind="$(echo "$target" | tr 'A-Z' 'a-z')"; scope="$(echo "$scope" | tr 'A-Z' 'a-z')"

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
logs="$here/.logs"
[ ! -L "$logs" ] || fail "refused: scripts/.logs is a link."
mkdir -p "$logs"
resolved="$(cd "$logs" && pwd -P)"
[ "$resolved" = "$logs" ] || fail "refused: a link on the way to scripts/.logs is not allowed."
file="$logs/dev-logins.json"
[ ! -L "$file" ] || fail "refused: the login file is a link."

if [ -t 0 ]; then
  read -r -p "Username: " username
  read -r -s -p "Password (not shown): " password
  echo
else
  IFS= read -r username || true
  IFS= read -r password || true
fi
[ -n "${username:-}" ] && [ "${#username}" -le 256 ] || fail "the username is missing or not acceptable."
[ -n "${password:-}" ] && [ "${#password}" -le 1024 ] || fail "the password is missing or not acceptable."

editor="$(mktemp "${TMPDIR:-/tmp}/dev-add-vault-login.XXXXXX.js")"
trap 'rm -f "$editor"' EXIT
cat > "$editor" <<'NODE'
const fs = require('fs');
const [file, tenant, kind, scope] = process.argv.slice(2);
const input = fs.readFileSync(0, 'utf8').split('\n');
const [username, password] = [input[0], input[1]];
const lockPath = file + '.lock';
let lock = null;
for (let i = 0; i < 200 && lock === null; i++) {
  try { lock = fs.openSync(lockPath, 'wx'); } catch (e) { Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 50); }
}
if (lock === null) { console.error('dev-add-vault-login: the login file is busy; try again.'); process.exit(1); }
// SE-R3-07: inside the try a failure sets process.exitCode and returns (never process.exit), so the finally below always removes the lock file.
const temp = file + '.' + Math.random().toString(16).slice(2) + '.tmp';
try {
  let rows = [];
  if (fs.existsSync(file)) {
    let doc;
    try { doc = JSON.parse(fs.readFileSync(file, 'utf8').replace(/^﻿/, '')); } catch (e) { console.error('dev-add-vault-login: the existing login file is not valid JSON; it was NOT changed.'); process.exitCode = 1; return; }
    if (!doc || !Array.isArray(doc.logins)) { console.error('dev-add-vault-login: the existing login file has no "logins" list; it was NOT changed.'); process.exitCode = 1; return; }
    rows = doc.logins.filter(r => !(String(r.tenantId || '').toLowerCase() === tenant && String(r.kind || '').toLowerCase() === kind && String(r.scope || '').toLowerCase() === scope));
  }
  rows.push({ tenantId: tenant, kind, scope, username, password });
  fs.writeFileSync(temp, JSON.stringify({ logins: rows }, null, 2));
  fs.renameSync(temp, file);
} finally {
  try { fs.unlinkSync(temp); } catch (e) { /* already swapped in */ }
  fs.closeSync(lock);
  try { fs.unlinkSync(lockPath); } catch (e) { /* gone */ }
}
NODE
printf '%s\n%s\n' "$username" "$password" | node "$editor" "$file" "$tenant" "$kind" "$scope"
unset username password
echo "Saved the Development login for credentials/$tenant/$kind/$scope (the local Credential Broker reads it by name; no restart is needed)."
