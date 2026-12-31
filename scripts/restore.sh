#!/usr/bin/env bash
# Restores a Bindex database from a backup made by scripts/backup.sh. This REPLACES the current data.
#
#   scripts/restore.sh backups/bindex-20261221-201500.dump            # Docker Compose install
#   scripts/restore.sh --plain backups/bindex-20261221-201500.dump    # any PostgreSQL (PGHOST, PGUSER, ...)
#   add --yes to skip the confirmation prompt
#
# For Compose installs the API and worker are stopped during the restore and started again after it.
# Restore into the same Bindex version that made the backup, or a newer one: newer versions apply
# their migrations on start-up. After restoring, check the audit chain under Audit -> Verify.
set -euo pipefail

mode="compose"
yes="no"
file=""
while [ $# -gt 0 ]; do
  case "$1" in
    --plain) mode="plain" ;;
    --compose) mode="compose" ;;
    --yes|-y) yes="yes" ;;
    -h|--help) sed -n '2,10p' "$0"; exit 0 ;;
    -*) echo "Unknown option: $1" >&2; exit 2 ;;
    *) file="$1" ;;
  esac
  shift
done

if [ -z "$file" ] || [ ! -f "$file" ]; then
  echo "Usage: scripts/restore.sh [--plain] [--yes] <backup file>" >&2
  exit 2
fi

db="${BINDEX_DB_NAME:-bindex}"
user="${BINDEX_DB_USER:-bindex}"

if [ "$yes" != "yes" ]; then
  read -r -p "This replaces all data in database '$db' with $file. Type the database name to continue: " answer
  [ "$answer" = "$db" ] || { echo "Cancelled."; exit 1; }
fi

if [ "$mode" = "compose" ]; then
  docker compose stop api worker
  docker compose exec -T postgres pg_restore -U "$user" -d "$db" --clean --if-exists --no-owner --single-transaction < "$file"
  docker compose start api worker
else
  pg_restore -d "$db" --clean --if-exists --no-owner --single-transaction "$file"
fi

echo "Restored $file into '$db'."
