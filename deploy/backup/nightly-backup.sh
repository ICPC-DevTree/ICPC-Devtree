#!/bin/bash
# SQL Server Express has no Agent, so this loop is the scheduler.
set -uo pipefail
hour="${BACKUP_HOUR_UTC:-0}"
while true; do
  now=$(date -u +%s)
  next=$(date -u -d "today ${hour}:00" +%s)
  (( next <= now )) && next=$(( next + 86400 ))
  sleep $(( next - now ))
  bash /scripts/backup-now.sh || echo "Backup FAILED" >&2
done
