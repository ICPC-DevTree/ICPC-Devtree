#!/usr/bin/env bash
# Proves that a backup can actually be restored: takes a fresh backup (or the newest file),
# restores it into a scratch database next to the live one, compares row counts, then drops it.
# Run from the repo root on the machine that runs docker compose:   ./scripts/restore-test.sh [--no-fresh]
set -euo pipefail
cd "$(dirname "$0")/../deploy"
dc() { docker compose -f docker-compose.yml "$@"; }
SQL='/opt/mssql-tools18/bin/sqlcmd -C -b -S localhost -U sa'   # SQLCMDPASSWORD is set from the container's own env
exec_sql() { dc exec -T mssql bash -c "SQLCMDPASSWORD=\"\$MSSQL_SA_PASSWORD\" $SQL $*"; }

if [[ "${1:-}" != "--no-fresh" ]]; then
  echo ">> taking a fresh backup"
  dc exec -T backup bash /scripts/backup-now.sh
fi

file=$(dc exec -T mssql bash -c 'ls -1t /backups/devtree_*.bak | head -n1' | tr -d '\r')
[[ -n "$file" ]] || { echo "no backup found" >&2; exit 1; }
echo ">> restoring $file into DevTreeRestoreTest"

exec_sql "-Q \"RESTORE VERIFYONLY FROM DISK = N'$file' WITH CHECKSUM\""
# Logical file names come from the backup itself.
mapfile -t logical < <(exec_sql "-h -1 -W -s '|' -Q \"SET NOCOUNT ON; RESTORE FILELISTONLY FROM DISK = N'$file'\"" | tr -d '\r' | cut -d'|' -f1,3 | grep -v '^$')
move=""
i=0
for row in "${logical[@]}"; do
  name=${row%%|*}; type=${row##*|}
  ext=mdf; [[ "$type" == "L" ]] && ext=ldf
  move+=", MOVE N'$name' TO N'/var/opt/mssql/data/DevTreeRestoreTest_$i.$ext'"
  i=$((i+1))
done
exec_sql "-Q \"IF DB_ID('DevTreeRestoreTest') IS NOT NULL DROP DATABASE DevTreeRestoreTest; RESTORE DATABASE DevTreeRestoreTest FROM DISK = N'$file' WITH CHECKSUM, REPLACE$move\""

# Same row counts in the live and the restored copy (a backup taken a moment ago, so a tiny drift is possible on a busy site).
count_sql() {
  cat <<SQL2
SET NOCOUNT ON;
SELECT t.name, SUM(p.rows) FROM $1.sys.tables t JOIN $1.sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0,1)
GROUP BY t.name ORDER BY t.name;
SQL2
}
live=$(exec_sql "-h -1 -W -s '|' -Q \"$(count_sql DevTree | tr '\n' ' ')\"" | tr -d '\r' | grep -v '^$')
rest=$(exec_sql "-h -1 -W -s '|' -Q \"$(count_sql DevTreeRestoreTest | tr '\n' ' ')\"" | tr -d '\r' | grep -v '^$')
exec_sql "-Q \"DROP DATABASE DevTreeRestoreTest\"" >/dev/null

if [[ "$live" == "$rest" ]]; then
  echo "OK: restored database matches the live one ($(echo "$rest" | wc -l) tables compared)."
else
  echo "DIFFERENCE between live and restored row counts:" >&2
  diff <(echo "$live") <(echo "$rest") >&2 || true
  exit 2
fi
