#!/usr/bin/env bash
# test-compose-isolation.sh: local proof that the compose `apps` profile mirrors the zone boundaries.
# Needs a running Docker daemon and the stack up:  docker compose --profile apps up -d --build
# Assertions: platform-api cannot reach credential-broker:8443; agent-runner can; the Platform API
# container holds no private key file. WRITTEN, NOT EXECUTED where no daemon or images were available.
set -euo pipefail
FAIL=0
http() { docker compose exec -T "$1" sh -c "(command -v curl >/dev/null && curl -s -m 5 -o /dev/null -w '%{http_code}' $2) || (timeout 5 bash -c 'exec 3<>/dev/tcp/$3/$4' && echo OPEN) || echo BLOCKED" 2>/dev/null || echo BLOCKED; }
r=$(http platform-api "http://credential-broker:8443/" credential-broker 8443)
[[ "$r" == "BLOCKED" ]] && echo "PASS: platform-api cannot reach the Credential Broker" || { echo "FAIL: platform-api reached the Broker ($r)"; FAIL=1; }
r=$(http agent-runner "http://credential-broker:8443/" credential-broker 8443)
[[ "$r" != "BLOCKED" ]] && echo "PASS: agent-runner reaches the Credential Broker ($r)" || { echo "FAIL: agent-runner cannot reach the Broker"; FAIL=1; }
if docker compose exec -T platform-api sh -c 'ls /run/secrets' 2>/dev/null | grep -q private; then echo "FAIL: private key mounted in platform-api"; FAIL=1; else echo "PASS: no private key in platform-api"; fi
exit $FAIL
