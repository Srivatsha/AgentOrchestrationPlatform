#!/usr/bin/env bash
# dev-vault-seed.sh: writes DEV-ONLY secrets into the optional HashiCorp Vault dev container (docker compose --profile vault up -d vault-seam)
# so the platform secrets seam (Secrets:Provider=HashiCorp) has something to read. Bash twin of dev-vault-seed.ps1.
#
# Writes, under secret/data/agentplatform/ (KV v2, key "value"; names are docs/secrets.md "Logical names"). Every rotatable secret gets TWO keys
# (VS-15: primary "dev-a" active, secondary "dev-b"), generation 0, with createdAt, in the wire format of docs/secrets.md:
#   artifacts/kek-ring, llm/provider-kek-ring, auth/user-token-signing-key   key rings {"active","generation","createdAt","keys":{"<id>":"<base64 of 32 bytes>"}}
#   service-auth/runner-private-key, runner-public-key   two freshly generated RSA 2048 pairs (PEM): a private key set and its public key set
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
    # The body goes through stdin (printf is a shell builtin), so the secret never appears in a process argument list.
    printf '{"data":{"value":"%s"}}' "$escaped" | curl -fsS -o /dev/null -X POST -H "X-Vault-Token: $VAULT_TOKEN" -H 'Content-Type: application/json' \
        --data-binary @- "$VAULT_ADDR/v1/$MOUNT/data/$PREFIX/$name"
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

# json_escape <text>: escapes backslash, quote and newline so the text can sit inside a JSON string.
json_escape() {
    printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' | awk 'BEGIN{ORS="\\n"} {print}' | sed -e 's/\\n$//'
}

# keyset_json <material a> <material b>: the wire format of a two-key set (VS-15: primary "dev-a" active, secondary "dev-b"), generation 0, both keys created now.
keyset_json() {
    local now a b
    now="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    a="$(json_escape "$1")"
    b="$(json_escape "$2")"
    printf '{"active":"dev-a","generation":0,"rotatedAt":"%s","createdAt":{"dev-a":"%s","dev-b":"%s"},"keys":{"dev-a":"%s","dev-b":"%s"}}' "$now" "$now" "$now" "$a" "$b"
}

# new_ring: a key ring with two random 32 byte keys (primary and secondary).
new_ring() { keyset_json "$(openssl rand -base64 32)" "$(openssl rand -base64 32)"; }

echo "==> Seeding dev secrets into $VAULT_ADDR (mount $MOUNT, prefix $PREFIX)"
# Wait up to 30 seconds for the vault to answer: a container started a moment ago is not ready yet.
for _ in $(seq 1 30); do
  curl -fsS -o /dev/null -H "X-Vault-Token: $VAULT_TOKEN" "$VAULT_ADDR/v1/sys/health?standbyok=true" && break
  sleep 1
done
if ! curl -fsS -o /dev/null -H "X-Vault-Token: $VAULT_TOKEN" "$VAULT_ADDR/v1/sys/health?standbyok=true"; then
    echo "Cannot reach the dev vault at $VAULT_ADDR. Start it: docker compose --profile vault up -d vault-seam" >&2
    exit 1
fi

seed artifacts/kek-ring new_ring
seed llm/provider-kek-ring new_ring
seed auth/user-token-signing-key new_ring

# The Runner's private key set and the Platform API's public key set are one pair of sets: write both or neither. Two key pairs (primary "dev-a"
# signs, secondary "dev-b" is accepted), so the rotation procedure in docs/secrets.md can be practised.
if [ "$FORCE" = "true" ] || ! exists service-auth/runner-private-key || ! exists service-auth/runner-public-key; then
    PRIV_A="$(openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 2>/dev/null)"
    PRIV_B="$(openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 2>/dev/null)"
    PUB_A="$(printf '%s\n' "$PRIV_A" | openssl rsa -pubout 2>/dev/null)"
    PUB_B="$(printf '%s\n' "$PRIV_B" | openssl rsa -pubout 2>/dev/null)"
    put_secret service-auth/runner-private-key "$(keyset_json "$PRIV_A" "$PRIV_B")"
    put_secret service-auth/runner-public-key "$(keyset_json "$PUB_A" "$PUB_B")"
    PRIV_A=""; PRIV_B=""; PUB_A=""; PUB_B=""
else
    echo "    kept  service-auth/runner-private-key and runner-public-key (already present)"
fi
echo "Done."
