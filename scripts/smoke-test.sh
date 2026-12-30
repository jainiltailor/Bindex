#!/usr/bin/env bash
# End-to-end smoke test for a running Bindex install.
#
# Signs in (or completes first-run setup), loads the two demo days, and checks that the
# overview, search, graph, access, reports, findings and audit endpoints give the expected answers.
# Run it against a fresh install with the demo enabled, for example after:
#   docker compose up -d --build postgres api
#   ./scripts/smoke-test.sh
#
# Settings (environment variables):
#   BINDEX_URL             API base URL                (default http://localhost:5080)
#   BINDEX_SMOKE_USER      admin user to create/use    (default admin)
#   BINDEX_SMOKE_PASSWORD  its password                (default Smoke-Test-Passw0rd!)
#   BINDEX_READY_TIMEOUT   seconds to wait for the API (default 120)
#
# Needs only bash and curl, so it runs in Git Bash on Windows as well as on Linux and macOS.
set -uo pipefail

BASE_URL="${BINDEX_URL:-http://localhost:5080}"
USER_NAME="${BINDEX_SMOKE_USER:-admin}"
PASSWORD="${BINDEX_SMOKE_PASSWORD:-Smoke-Test-Passw0rd!}"
READY_TIMEOUT="${BINDEX_READY_TIMEOUT:-120}"

jar="$(mktemp)"
body="$(mktemp)"
trap 'rm -f "$jar" "$body"' EXIT

passed=0
failed=0

pass() { echo "PASS  $1"; passed=$((passed + 1)); }
fail() { echo "FAIL  $1"; [ -n "${2:-}" ] && echo "      $2"; failed=$((failed + 1)); }

# api METHOD PATH [JSON]  -> prints the HTTP status; the response body is in $body.
api() {
  local method="$1" path="$2" data="${3:-}"
  local args=(-sS -o "$body" -w '%{http_code}' -b "$jar" -c "$jar" -H "X-Bindex-Client: smoke-test" -X "$method")
  if [ -n "$data" ]; then
    args+=(-H "Content-Type: application/json" --data "$data")
  fi
  curl "${args[@]}" "$BASE_URL$path" 2>/dev/null || echo "000"
}

# json_number KEY  -> first number value of "KEY": in the last response.
json_number() { grep -o "\"$1\":[0-9]*" "$body" | head -1 | cut -d: -f2; }

# json_string KEY  -> first string value of "KEY": in the last response.
json_string() { grep -o "\"$1\":\"[^\"]*\"" "$body" | head -1 | cut -d'"' -f4; }

echo "Bindex smoke test against $BASE_URL"
echo

# 1. Wait until the API and its database are ready.
deadline=$((SECONDS + READY_TIMEOUT))
until [ "$(api GET /api/health/ready)" = "200" ]; do
  if [ "$SECONDS" -ge "$deadline" ]; then
    fail "API ready within ${READY_TIMEOUT}s" "$(cat "$body" 2>/dev/null)"
    echo; echo "Result: $passed passed, $failed failed"; exit 1
  fi
  sleep 2
done
pass "API is ready"

# 2. Sign in, completing first-run setup if no administrator exists yet.
api GET /api/auth/status > /dev/null
mode="$(json_string mode)"
if [ "$mode" = "Disabled" ]; then
  pass "Authentication disabled (development mode); no sign-in needed"
elif grep -q '"setupRequired":true' "$body"; then
  status="$(api POST /api/auth/setup "{\"userName\":\"$USER_NAME\",\"displayName\":\"Smoke Test\",\"password\":\"$PASSWORD\"}")"
  [ "$status" = "200" ] && pass "First-run setup created '$USER_NAME'" || fail "First-run setup (HTTP $status)" "$(cat "$body")"
else
  status="$(api POST /api/auth/login "{\"userName\":\"$USER_NAME\",\"password\":\"$PASSWORD\"}")"
  [ "$status" = "200" ] && pass "Signed in as '$USER_NAME'" || fail "Sign-in (HTTP $status)" "$(cat "$body")"
fi

status="$(api GET /api/auth/me)"
[ "$status" = "200" ] && pass "Session is valid ($(json_string role))" || fail "Current user (HTTP $status)" "$(cat "$body")"

# 3. Load demo day 1, then day 2.
for day in 1 2; do
  status="$(api POST "/api/demo/sync?day=$day")"
  if [ "$status" = "200" ]; then
    pass "Demo day $day synced"
  elif [ "$status" = "404" ]; then
    fail "Demo day $day synced" "The demo is not enabled: set Bindex__Demo__Enabled=true."
  else
    fail "Demo day $day synced (HTTP $status)" "$(cat "$body")"
  fi
done

# 4. Overview counts after day 2: 200 people + 2 new hires; 503 devices - 5 removed cameras.
status="$(api GET /api/overview)"
users="$(json_number User)"
devices="$(json_number Device)"
if [ "$status" = "200" ] && [ "${users:-0}" = "202" ] && [ "${devices:-0}" = "498" ]; then
  pass "Overview after day 2: $users users, $devices devices"
else
  fail "Overview after day 2 (HTTP $status): expected 202 users and 498 devices, got ${users:-?} and ${devices:-?}"
fi

# 5. Search finds a known demo user, and its graph, access and timeline load.
status="$(api GET "/api/entities?q=priya.brown&type=User&limit=5")"
user_id="$(json_string id)"
if [ "$status" = "200" ] && [ -n "$user_id" ]; then
  pass "Search found a demo user"
  status="$(api GET "/api/entities/$user_id/graph?depth=2")"
  grep -q '"nodes":\[{' "$body" && [ "$status" = "200" ] && pass "User graph has nodes" || fail "User graph (HTTP $status)"
  status="$(api GET "/api/entities/$user_id/access")"
  [ "$status" = "200" ] && pass "Effective access loads" || fail "Effective access (HTTP $status)"
  status="$(api GET "/api/entities/$user_id/timeline")"
  [ "$status" = "200" ] && pass "Timeline loads" || fail "Timeline (HTTP $status)"
else
  fail "Search for a demo user (HTTP $status)" "$(cat "$body")"
fi

# 6. Every report runs, and the open findings include the leavers who still sign in.
for report in access devices models findings device-usage; do
  status="$(api GET "/api/reports/$report?format=csv")"
  lines="$(grep -c . "$body" || true)"
  if [ "$status" = "200" ] && [ "${lines:-0}" -ge 2 ]; then
    pass "Report '$report' ($((lines - 1)) rows)"
  else
    fail "Report '$report' (HTTP $status, ${lines:-0} lines)"
  fi
done
status="$(api GET "/api/policy/findings?status=open&rule=leaver-still-active")"
still_active="$(grep -o '"ruleId":"leaver-still-active"' "$body" | wc -l | tr -d ' ')"
if [ "$status" = "200" ] && [ "$still_active" = "3" ]; then
  pass "Findings: 3 leavers still signing in"
else
  fail "Findings: expected 3 leaver-still-active findings (HTTP $status, got $still_active)"
fi

# 7. The audit chain is intact.
status="$(api GET /api/audit/verify)"
if [ "$status" = "200" ] && grep -q '"isValid":true' "$body"; then
  pass "Audit chain verified ($(json_number eventsChecked) events)"
else
  fail "Audit chain verification (HTTP $status)" "$(cat "$body")"
fi

# 8. Changes without the client header are refused (cross-site protection).
status="$(curl -sS -o /dev/null -w '%{http_code}' -b "$jar" -X POST "$BASE_URL/api/demo/sync?day=1" 2>/dev/null || echo 000)"
if [ "$mode" = "Disabled" ]; then
  pass "Cross-site check skipped (authentication disabled)"
elif [ "$status" = "403" ]; then
  pass "Change without the client header is refused"
else
  fail "Change without the client header should be refused (HTTP $status)"
fi

echo
echo "Result: $passed passed, $failed failed"
[ "$failed" -eq 0 ]
