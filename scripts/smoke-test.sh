#!/usr/bin/env bash
# Black-box smoke test against a running ParkOps stack.
#   smoke-test.sh <base-url> [--read-only]
# --read-only skips writes (used against production after a deploy).
set -euo pipefail

BASE="${1:?base url required}"
MODE="${2:-}"
fail() { echo "SMOKE FAIL: $*" >&2; exit 1; }

wait_ready() {
  for _ in $(seq 1 45); do
    if curl -fsS --max-time 3 "$BASE/health/ready" >/dev/null 2>&1; then return 0; fi
    sleep 2
  done
  fail "$BASE/health/ready never became ready"
}

wait_ready
echo "ready: $(curl -fsS "$BASE/health/ready")"

curl -fsS "$BASE/health/live" >/dev/null || fail "liveness"
curl -fsS "$BASE/version" || fail "version"; echo
parks=$(curl -fsS "$BASE/api/parks") || fail "list parks"
[[ "$(jq length <<<"$parks")" -ge 1 ]] || fail "no parks returned"

code=$(curl -s -o /dev/null -w '%{http_code}' "$BASE/api/staff/requests")
[[ "$code" == "401" ]] || fail "staff endpoint should require auth (got $code)"

code=$(curl -s -o /dev/null -w '%{http_code}' "$BASE/v1/routes/optimize" -X POST)
[[ "$code" == "404" ]] || fail "dispatcher must not be exposed at the edge (got $code)"
code=$(curl -s -o /dev/null -w '%{http_code}' "$BASE/internal/notifications/claim" -X POST)
[[ "$code" == "404" ]] || fail "internal notification API must not be exposed at the edge (got $code)"

if [[ "$MODE" != "--read-only" ]]; then
  created=$(curl -fsS -X POST "$BASE/api/requests" -H 'Content-Type: application/json' \
    -d '{"category":"Lighting","description":"Smoke test: lamp post out near the fountain","latitude":40.0125,"longitude":-105.2750}') \
    || fail "submit request"
  code_=$(jq -r .trackingCode <<<"$created")
  [[ "$code_" == PK-* ]] || fail "bad tracking code: $created"
  curl -fsS "$BASE/api/requests/$code_" | jq -e '.status' >/dev/null || fail "track request"
  echo "created and tracked $code_"
fi

echo "SMOKE OK: $BASE"
