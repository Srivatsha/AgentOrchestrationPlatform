#!/usr/bin/env bash
# test-credential-broker-isolation.sh: the connectivity test
# docs/network-isolation-design.md's "Connectivity test plan" section
# describes. WRITTEN, NOT EXECUTED - see that doc and this chunk's
# completion report for why: it needs a real OCP cluster with
# infra/terraform/network-policy.tf applied and a real `credential-broker`
# Service/Deployment (build-credential-broker doesn't exist yet). Lives in
# its own directory under infra/ rather than beside network-policy.tf because
# it's a validation artifact run manually/from CI against a live cluster,
# not something `terraform apply` ever invokes itself.
#
# Usage: ./test-credential-broker-isolation.sh <execution-namespace> <webtier-namespace> <broker-port>
# Requires: oc (or kubectl against an OCP-compatible cluster) authenticated
# with permission to create/delete pods in both namespaces.
set -euo pipefail

EXEC_NS="${1:?usage: $0 <execution-namespace> <webtier-namespace> <broker-port>}"
WEB_NS="${2:?usage: $0 <execution-namespace> <webtier-namespace> <broker-port>}"
BROKER_PORT="${3:?usage: $0 <execution-namespace> <webtier-namespace> <broker-port>}"
BROKER_HOST="credential-broker.${EXEC_NS}.svc.cluster.local"

OC="${OC_BIN:-oc}"
FAILURES=0

# run_probe: creates a short-lived curl pod with the given labels in the
# given namespace, runs one curl against the Broker, records whether it
# connected, then deletes the pod regardless of outcome - each probe cleans
# up after itself so a failed assertion doesn't leave debris in the cluster.
run_probe() {
    local ns="$1" name="$2" labels="$3"
    "$OC" run "$name" --restart=Never -n "$ns" \
        --image=curlimages/curl:8.10.1 \
        --labels="$labels" \
        --command -- sh -c "curl -sS --max-time 5 -o /dev/null -w '%{http_code}' http://${BROKER_HOST}:${BROKER_PORT}/ || echo CONNECT_FAILED" \
        >/dev/null

    "$OC" wait --for=condition=Ready "pod/$name" -n "$ns" --timeout=30s >/dev/null 2>&1 || true
    "$OC" wait --for=jsonpath='{.status.phase}'=Succeeded "pod/$name" -n "$ns" --timeout=30s >/dev/null 2>&1 || true

    local result
    result="$("$OC" logs "pod/$name" -n "$ns" 2>/dev/null || echo CONNECT_FAILED)"
    "$OC" delete pod "$name" -n "$ns" --ignore-not-found=true --wait=false >/dev/null 2>&1 || true
    echo "$result"
}

assert_denied() {
    local description="$1" result="$2"
    if [[ "$result" == "CONNECT_FAILED" ]]; then
        echo "PASS: $description (denied, as expected)"
    else
        echo "FAIL: $description (expected denial, got HTTP $result)"
        FAILURES=$((FAILURES + 1))
    fi
}

assert_allowed() {
    local description="$1" result="$2"
    if [[ "$result" != "CONNECT_FAILED" ]]; then
        echo "PASS: $description (reached the Broker, HTTP $result)"
    else
        echo "FAIL: $description (expected a response, connection failed)"
        FAILURES=$((FAILURES + 1))
    fi
}

echo "1/3: web-tier pod -> Credential Broker (expect denied)"
result1=$(run_probe "$WEB_NS" "isolation-probe-webtier" "network-segment=web-tier")
assert_denied "web-tier namespace cannot reach the Broker" "$result1"

echo "2/3: correctly-labeled execution-plane pod -> Credential Broker (expect allowed)"
result2=$(run_probe "$EXEC_NS" "isolation-probe-execution-ok" "network-segment=execution-plane")
assert_allowed "labeled execution-plane pod can reach the Broker" "$result2"

echo "3/3: unlabeled pod inside the execution-plane namespace -> Credential Broker (expect denied)"
result3=$(run_probe "$EXEC_NS" "isolation-probe-execution-unlabeled" "network-segment=none")
assert_denied "unlabeled pod in the execution-plane namespace cannot reach the Broker" "$result3"

if [[ "$FAILURES" -gt 0 ]]; then
    echo ""
    echo "$FAILURES assertion(s) failed - the isolation policy is not behaving as designed."
    exit 1
fi

echo ""
echo "All isolation assertions passed."
