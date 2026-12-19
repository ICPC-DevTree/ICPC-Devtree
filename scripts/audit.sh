#!/usr/bin/env bash
# Dependency + secrets audit. Exit code is non-zero when something needs attention.
set -uo pipefail
cd "$(dirname "$0")/.."
rc=0

echo "== npm audit (web, production dependencies) =="
(cd web && npm audit --omit=dev --audit-level=moderate) || rc=1

echo; echo "== NuGet vulnerable packages (needs the .NET SDK and nuget.org) =="
if command -v dotnet >/dev/null; then
  out=$(cd api && dotnet list package --vulnerable --include-transitive 2>&1) || true
  echo "$out"
  grep -q "has the following vulnerable packages" <<<"$out" && rc=1
else echo "dotnet not installed - skipped"; fi

echo; echo "== secrets scan (working tree + git history) =="
pat='(AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{35}|gsk_[0-9A-Za-z]{20,}|[0-9]{8,10}:[A-Za-z0-9_-]{35}|-----BEGIN [A-Z ]*PRIVATE KEY-----|(password|secret|apikey|api_key|token)["'"'"' ]*[:=]["'"'"' ]*[A-Za-z0-9+/_-]{16,})'
hits=$(git grep -nIiE "$pat" -- . ':!*.lock' ':!package-lock.json' ':!scripts/audit.sh' | grep -vE '\$\{|:\?|example|placeholder|Fake|fake|changeme' || true)
hist=$(git log -p --all -G"$pat" --pretty=format:'%h' -- . ':!package-lock.json' ':!scripts/audit.sh' | grep -iE "^\+.*$pat" | grep -vE '\$\{|:\?|example|placeholder|fake|Fake' || true)
[[ -n "$hits" ]] && { echo "possible secrets in the tree:"; echo "$hits"; rc=1; }
[[ -n "$hist" ]] && { echo "possible secrets in history:"; echo "$hist" | head; rc=1; }
git ls-files | grep -E '(^|/)\.env$' && { echo ".env is tracked!"; rc=1; }
[[ $rc -eq 0 ]] && echo "clean"
exit $rc
