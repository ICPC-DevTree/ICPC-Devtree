#!/bin/bash
# Usage: scripts/add-migration.sh InitialCreate   (needs only Docker)
set -euo pipefail
name="${1:?usage: add-migration.sh <Name>}"
[[ "$name" =~ ^[A-Za-z][A-Za-z0-9_]*$ ]] || { echo "Invalid migration name" >&2; exit 1; }
root="$(cd "$(dirname "$0")/.." && pwd)"
docker run --rm -e ASPNETCORE_ENVIRONMENT=Development -e ConnectionStrings__Default="Server=x;Database=x" -e ConnectionStrings__Migrator="Server=x;Database=x" -v "$root/api:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0 sh -c \
  "dotnet tool restore && dotnet restore && dotnet ef migrations add $name -p src/DevTree.Infrastructure -s src/DevTree.Api -o Persistence/Migrations"
