#!/bin/bash
# Writes one full backup to /backups and prunes old ones. Expects SQLCMDPASSWORD.
set -euo pipefail
file="/backups/devtree_$(date -u +%Y%m%d_%H%M%S).bak"
/opt/mssql-tools18/bin/sqlcmd -C -b -S mssql -U devtree_backup \
  -Q "BACKUP DATABASE [DevTree] TO DISK = N'$file' WITH CHECKSUM, INIT"
find /backups -name 'devtree_*.bak' -mtime "+${BACKUP_KEEP_DAYS:-14}" -delete
echo "Backup written: $file"
