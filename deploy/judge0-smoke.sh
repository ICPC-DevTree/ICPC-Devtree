#!/bin/sh
# Runs INSIDE the judge0-server container: submits print(42) and prints the verdict.
# Copied and started by setup-everything.ps1 / diagnose.ps1.
T="$AUTHN_TOKEN"
H='Content-Type: application/json'
ID=$(curl -s -X POST -H "X-Auth-Token: $T" -H "$H" "http://localhost:2358/submissions?base64_encoded=false&wait=false" -d '{"source_code":"print(42)","language_id":71}' | sed -n 's/.*"token":"\([^"]*\)".*/\1/p')
[ -z "$ID" ] && { echo "SMOKE: FAIL (no submission token - server not ready or auth problem)"; exit 1; }
i=0
while [ $i -lt 20 ]; do
  R=$(curl -s -H "X-Auth-Token: $T" "http://localhost:2358/submissions/$ID?base64_encoded=false&fields=stdout,status,stderr,message")
  case "$R" in
    *'"id":1,'*|*'"id":2,'*) sleep 1; i=$((i+1)); continue;;
  esac
  break
done
case "$R" in
  *'"stdout":"42'*) echo "SMOKE: OK (Judge0 ran Python and returned 42)"; exit 0;;
  *) echo "SMOKE: FAIL"; echo "$R"; exit 2;;
esac
