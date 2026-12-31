#!/usr/bin/env bash
# Backs up the Bindex database to a compressed pg_dump file.
#
#   scripts/backup.sh                      # Docker Compose install: dumps the 'postgres' service
#   scripts/backup.sh --plain              # any PostgreSQL: uses PGHOST, PGPORT, PGUSER, PGPASSWORD
#   scripts/backup.sh --out /backups       # where to write the file (default: ./backups)
#
# Settings (environment variables):
#   BINDEX_DB_NAME   database name (default bindex)
#   BINDEX_DB_USER   database user for Compose installs (default bindex)
#
# The file holds everything Bindex stores, including the audit log and its hash chain, accounts
# (password hashes only) and the keys that protect sign-in cookies. Keep it as safe as the database.
set -euo pipefail

mode="compose"
out_dir="backups"
while [ $# -gt 0 ]; do
  case "$1" in
    --plain) mode="plain" ;;
    --compose) mode="compose" ;;
    --out) out_dir="$2"; shift ;;
    -h|--help) sed -n '2,15p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done

db="${BINDEX_DB_NAME:-bindex}"
user="${BINDEX_DB_USER:-bindex}"
mkdir -p "$out_dir"
file="$out_dir/bindex-$(date -u +%Y%m%d-%H%M%S).dump"

if [ "$mode" = "compose" ]; then
  docker compose exec -T postgres pg_dump -U "$user" -d "$db" -Fc > "$file"
else
  pg_dump -d "$db" -Fc -f "$file"
fi

# A dump that pg_restore cannot list is not a backup.
if [ "$mode" = "compose" ]; then
  docker compose exec -T postgres pg_restore --list < "$file" > /dev/null
else
  pg_restore --list "$file" > /dev/null
fi

echo "Backup written: $file ($(du -h "$file" | cut -f1))"
