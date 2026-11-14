#!/usr/bin/env bash
# test-internal-route-isolation.sh: proves the /internal/v1 ingress rule of
# docs/network-isolation-design.md. WRITTEN, NOT EXECUTED (needs a live cluster with
# infra/k8s/base/webtier applied and the Platform API running).
# The Runner's service routes must be answered only to execution-zone callers:
#   1. via the PUBLIC route host, /internal/v1/... must not reach the API (expect 404 or 403 from the
#      router, never a response produced by the Platform API).
#   2. from an execution-zone pod labeled network-segment=execution-plane, the in-cluster Service
#      must answer (an unauthenticated request gets HTTP 401 from the API: the host was reached).
#   3. from an unlabeled pod in the execution namespace, the connection must be refused or time out.
# Usage: ./test-internal-route-isolation.sh <execution-namespace> <webtier-namespace> <public-base-url>
set -euo pipefail
EXEC_NS="${1:?usage: $0 <execution-namespace> <webtier-namespace> <public-base-url>}"
WEB_NS="${2:?usage: $0 <execution-namespace> <webtier-namespace> <public-base-url>}"
PUBLIC_URL="${3:?usage: $0 <execution-namespace> <webtier-namespace> <public-base-url>}"
INTERNAL_URL="http://platform-api-internal.${WEB_NS}.svc.cluster.local:5000/internal/v1/approval-tasks"
OC="${OC_BIN:-oc}"
FAILURES=0

# probe: runs one curl from a short-lived pod with the given labels and prints the HTTP code or CONNECT_FAILED.
probe() {
    local ns="$1" name="$2" labels="$3"
    "$OC" run "$name" --restart=Never -n "$ns" --image=curlimages/curl:8.10.1 --labels="$labels" \
        --command -- sh -c "curl -sS --max-time 5 -o /dev/null -w '%{http_code}' ${INTERNAL_URL} || echo CONNECT_FAILED" >/dev/null
    "$OC" wait --for=jsonpath='{.status.phase}'=Succeeded "pod/$name" -n "$ns" --timeout=40s >/dev/null 2>&1 || true
    local out; out="$("$OC" logs "pod/$name" -n "$ns" 2>/dev/null || echo CONNECT_FAILED)"
    "$OC" delete pod "$name" -n "$ns" --ignore-not-found=true --wait=false >/dev/null 2>&1 || true
    echo "$out"
}
fail() { echo "FAIL: $1"; FAILURES=$((FAILURES + 1)); }

echo "1/3: public route /internal/v1 (expect 404 or 403 from the router, not the API)"
code=$(curl -sS --max-time 10 -o /dev/null -w '%{http_code}' "${PUBLIC_URL%/}/internal/v1/approval-tasks" || echo CONNECT_FAILED)
if [[ "$code" == "404" || "$code" == "403" || "$code" == "CONNECT_FAILED" ]]; then echo "PASS: public ingress does not route /internal/v1 (got $code)"; else fail "public ingress answered /internal/v1 with $code"; fi

echo "2/3: labeled execution-zone pod -> Platform API internal route (expect 401: reached, unauthenticated)"
r=$(probe "$EXEC_NS" "internal-probe-exec-ok" "network-segment=execution-plane")
if [[ "$r" == "401" ]]; then echo "PASS: execution zone reaches the internal route (401)"; else fail "expected 401 from the execution zone, got $r"; fi

echo "3/3: unlabeled pod in the execution namespace -> Platform API (expect refused)"
r=$(probe "$EXEC_NS" "internal-probe-exec-unlabeled" "network-segment=none")
if [[ "$r" == "CONNECT_FAILED" ]]; then echo "PASS: unlabeled pod is denied"; else fail "unlabeled pod got HTTP $r"; fi

[[ "$FAILURES" -eq 0 ]] && echo "All internal-route assertions passed." || { echo "$FAILURES assertion(s) failed."; exit 1; }
