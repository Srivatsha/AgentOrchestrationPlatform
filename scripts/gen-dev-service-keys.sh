#!/usr/bin/env bash
# gen-dev-service-keys.sh: creates a throwaway RSA key pair for the service-token scheme in .dev-keys/
# (gitignored). The PRIVATE key is for the Agent Runner only; the PUBLIC key is for the Platform API only.
# Used by the `apps` profile of docker-compose.yml. Never commit the output; never reuse it outside a laptop.
set -euo pipefail
dir="$(cd "$(dirname "$0")/.." && pwd)/.dev-keys"
mkdir -p "$dir"
if [ ! -f "$dir/service-private.pem" ]; then
  openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$dir/service-private.pem"
  openssl pkey -in "$dir/service-private.pem" -pubout -out "$dir/service-public.pem"
  chmod 600 "$dir/service-private.pem"
  echo "Generated $dir/service-private.pem (Runner only) and service-public.pem (Platform API only)."
else
  echo "Keys already exist in $dir."
fi
