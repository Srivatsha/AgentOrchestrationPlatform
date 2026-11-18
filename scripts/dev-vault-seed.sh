#!/usr/bin/env bash
# dev-vault-seed.sh: writes DEV-ONLY secrets into the optional HashiCorp Vault dev container (docker compose --profile vault up -d vault-seam)
# so the platform secrets seam (Secrets:Provider=HashiCorp) has something to read. Bash twin of dev-vault-seed.ps1.
#
# Writes, under secret/data/agentplatform/ (KV v2, key "value"; names are docs/secrets.md "Logical names"):
#   artifacts/kek-ring, llm/provider-kek-ring        key rings in the wire format {"active":"<id>","keys":{"<id>":"<base64 of 32 bytes>"}}
#   service-auth/runner-private-key, runner-public-key   a freshly generated RSA 2048 pair (PEM)
# Every value is random, generated at run time, and written ONLY to the vault: nothing is written to disk or git. An existing secret is
# kept (so data encrypted earlier still decrypts) unless FORCE=true. The dev vault is in memory, so re-run this after a container restart.
# Needs: curl, openssl. Env: VAULT_ADDR (default http://127.0.0.1:${AGENTPLATFORM_VAULT_PORT:-6200}), VAULT_TOKEN (default the compose dev root token).
set -euo pipefail

VAULT_ADDR="${VAULT_ADDR:-http://127.0.0.1:${AGENTPLATFORM_VAULT_PORT:-6200}}"
VAULT_TOKEN="${VAULT_TOKEN:-devonly-seam-root-token}"
MOUNT="${VAULT_MOUNT:-secret}"
PREFIX="${VAULT_PATH_PREFIX:-agentplatform}"
FORCE="${FORCE:-false}"

# Returns success when the logical name already holds a value.
exists() {
    curl -s -o /dev/null -w '%{http_code}' -H "X-Vault-Token: $VAULT_TOKEN" "$VAULT_ADDR/v1/$MOUNT/data/$PREFIX/$1" | grep -q '^200$'
}

# put_secret <name> <value>: JSON-escapes the value (backslash, quote, newline) and writes it as KV v2 key "value".
put_secret() {
    local name="$1" value="$2" escaped
    escaped="$(printf '%s' "$value" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' | awk 'BEGIN{ORS="\\n"} {print}' | sed -e 's/\\n$//')"
    curl -fsS -o /dev/null -X POST -H "X-Vault-Token: $VAULT_TOKEN" -H 'Content-Type: application/json' \
        -d "{\"data\":{\"value\":\"$escaped\"}}" "$VAULT_ADDR/v1/$MOUNT/data/$PREFIX/$name"
    echo "    wrote $name"
}

# seed <name> <generator function>: writes only when absent (or FORCE=true).
seed() {
    if [ "$FORCE" != "true" ] && exists "$1"; then
        echo "    kept  $1 (already present; FORCE=true replaces it)"
        return
    fi
    put_secret "$1" "$("$2")"
}

new_ring() { printf '{"active":"dev-1","keys":{"dev-1":"%s"}}' "$(openssl rand -base64 32)"; }
KEY_PEM=""

echo "==> Seeding dev secrets into $VAULT_ADDR (mount $MOUNT, prefix $PREFIX)"
if ! curl -fsS -o /dev/null -H "X-Vault-Token: $VAULT_TOKEN" "$VAULT_ADDR/v1/sys/health?standbyok=true"; then
    echo "Cannot reach the dev vault at $VAULT_ADDR. Start it: docker compose --profile vault up -d vault-seam" >&2
    exit 1
fi

seed artifacts/kek-ring new_ring
seed llm/provider-kek-ring new_ring

# The Runner private and public key are one pair: write both or neither.
if [ "$FORCE" = "true" ] || ! exists service-auth/runner-private-key || ! exists service-auth/runner-public-key; then
    KEY_PEM="$(openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 2>/dev/null)"
    put_secret service-auth/runner-private-key "$KEY_PEM"
    put_secret service-auth/runner-public-key "$(printf '%s\n' "$KEY_PEM" | openssl rsa -pubout 2>/dev/null)"
    KEY_PEM=""
else
    echo "    kept  service-auth/runner-private-key and runner-public-key (already present)"
fi
echo "Done."
