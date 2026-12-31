#!/usr/bin/env bash
# Upgrade test: proves a database made by an older Bindex keeps all its data, and an intact audit chain,
# when a newer Bindex starts on it and applies its migrations.
#
#   scripts/upgrade-test.sh <base git ref> [<head git ref>]
#
# 1. Builds the API at <base>, starts it on a fresh database and loads demo day 1.
# 2. Records the overview counts and the audit chain head, then stops it.
# 3. Builds the API at <head> (default: the working tree), starts it on the same database (migrations run).
# 4. Checks the counts are unchanged, the chain still verifies up to the recorded head, and day 2 still syncs.
#
# Needs git, the .NET SDK, curl, python3 and PostgreSQL client tools. The database server comes from
# PGHOST, PGPORT, PGUSER and PGPASSWORD (default localhost:5432, user bindex).
set -euo pipefail

base_ref="${1:?Usage: scripts/upgrade-test.sh <base git ref> [<head git ref>]}"
head_ref="${2:-}"
repo="$(git rev-parse --show-toplevel)"
work="$(mktemp -d)"
port="${BINDEX_UPGRADE_PORT:-5091}"
db="bindex_upgrade_$$"
export PGHOST="${PGHOST:-localhost}" PGPORT="${PGPORT:-5432}" PGUSER="${PGUSER:-bindex}"
api_pid=""

cleanup() {
  [ -n "$api_pid" ] && kill "$api_pid" 2>/dev/null || true
  dropdb --if-exists "$db" 2>/dev/null || true
  git -C "$repo" worktree remove --force "$work/base" 2>/dev/null || true
  git -C "$repo" worktree remove --force "$work/head" 2>/dev/null || true
  rm -rf "$work"
}
trap cleanup EXIT

step() { echo "==> $1"; }
fail() { echo "FAIL: $1" >&2; [ -f "$work/api.log" ] && tail -40 "$work/api.log" >&2; exit 1; }

publish() { # publish <source dir> <output dir>
  dotnet publish "$1/src/Bindex.Api/Bindex.Api.csproj" -c Release -o "$2" --nologo -v quiet > "$work/publish.log" 2>&1 \
    || { cat "$work/publish.log" >&2; fail "could not build the API from $1"; }
}

start_api() { # start_api <published dir>
  ( cd "$1" && \
    ConnectionStrings__Bindex="Host=$PGHOST;Port=$PGPORT;Database=$db;Username=$PGUSER;Password=${PGPASSWORD:-}" \
    Bindex__Database__MigrateOnStartup=true \
    Bindex__Demo__Enabled=true \
    Bindex__Auth__Mode=Disabled \
    ASPNETCORE_URLS="http://127.0.0.1:$port" \
    ASPNETCORE_ENVIRONMENT=Production \
    dotnet Bindex.Api.dll > "$work/api.log" 2>&1 ) &
  api_pid=$!
  for _ in $(seq 1 90); do
    if curl -fsS "http://127.0.0.1:$port/api/health/ready" > /dev/null 2>&1; then return 0; fi
    kill -0 "$api_pid" 2>/dev/null || fail "the API exited during start-up"
    sleep 1
  done
  fail "the API did not become ready"
}

stop_api() {
  kill "$api_pid" 2>/dev/null || true
  wait "$api_pid" 2>/dev/null || true
  api_pid=""
}

get() { curl -fsS -H "X-Bindex-Client: upgrade-test" "http://127.0.0.1:$port$1"; }
post() { curl -fsS -X POST -H "X-Bindex-Client: upgrade-test" "http://127.0.0.1:$port$1"; }

counts() { # the parts of the overview that an upgrade must not change
  get /api/overview | python3 -c '
import json, sys
o = json.load(sys.stdin)
keep = {k: o[k] for k in ("entities", "relationships", "grants") if k in o}
print(json.dumps(keep, sort_keys=True))'
}

step "Building $base_ref"
git -C "$repo" worktree add --detach "$work/base" "$base_ref" > /dev/null
publish "$work/base" "$work/base-api"

if [ -n "$head_ref" ]; then
  step "Building $head_ref"
  git -C "$repo" worktree add --detach "$work/head" "$head_ref" > /dev/null
  publish "$work/head" "$work/head-api"
else
  step "Building the working tree"
  publish "$repo" "$work/head-api"
fi

step "Creating database $db"
createdb "$db"

step "Old version: load demo day 1"
start_api "$work/base-api"
post "/api/demo/sync?day=1" > /dev/null || fail "demo day 1 did not load on the old version"
before="$(counts)"
head_json="$(get /api/audit/verify)"
valid="$(echo "$head_json" | python3 -c 'import json,sys; print(json.load(sys.stdin)["isValid"])')"
[ "$valid" = "True" ] || fail "the audit chain was not valid before the upgrade"
head_id="$(echo "$head_json" | python3 -c 'import json,sys; print(json.load(sys.stdin)["head"]["eventId"])')"
head_hash="$(echo "$head_json" | python3 -c 'import json,sys; print(json.load(sys.stdin)["head"]["hash"])')"
echo "    counts: $before"
echo "    chain head: event $head_id"
stop_api

step "New version: start on the same database (migrations apply)"
start_api "$work/head-api"
after="$(counts)"
echo "    counts: $after"
[ "$before" = "$after" ] || fail "counts changed during the upgrade"

verify="$(get "/api/audit/verify?expectedHeadId=$head_id&expectedHeadHash=$head_hash")"
echo "$verify" | python3 -c 'import json,sys; v=json.load(sys.stdin); sys.exit(0 if v["isValid"] else 1)' \
  || fail "the audit chain no longer verifies against the head recorded before the upgrade: $verify"

step "New version: sync demo day 2"
post "/api/demo/sync?day=2" > /dev/null || fail "demo day 2 did not sync after the upgrade"
get /api/audit/verify | python3 -c 'import json,sys; sys.exit(0 if json.load(sys.stdin)["isValid"] else 1)' \
  || fail "the audit chain is not valid after syncing on the new version"
stop_api

echo "PASS: upgrade from $base_ref keeps all data and an intact audit chain."
