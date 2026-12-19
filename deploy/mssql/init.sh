#!/bin/bash
set -euo pipefail

# The passwords are substituted into T-SQL and connection strings, so reject unsafe characters.
for name in APP_DB_PASSWORD MIGRATOR_DB_PASSWORD BACKUP_DB_PASSWORD; do
  if [[ "${!name}" == *[\'\"\;\$]* ]]; then
    echo "$name must not contain ' \" ; or \$" >&2
    exit 1
  fi
done

# sqlcmd reads $(VAR) from the environment, so secrets never appear on the command line.
/opt/mssql-tools18/bin/sqlcmd -C -b -S mssql -U sa -i /init/init.sql
