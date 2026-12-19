#!/usr/bin/env bash
# Installs Judge0 v1.13.1 (code-execution sandbox for the contest arena) on a FRESH Ubuntu 22.04 x86_64 VPS.
#   1) ssh root@YOUR_VPS_IP
#   2) bash setup-judge0.sh          (it may reboot the server once - just ssh in again and re-run the same command)
#   Free home-lab mode (VirtualBox VM, no public IP):  TUNNEL=1 bash setup-judge0.sh   -> prints a free https://...trycloudflare.com address
set -euo pipefail
[ "$(id -u)" = 0 ] || { echo "Run as root (sudo -i)"; exit 1; }
[ "$(uname -m)" = x86_64 ] || { echo "This needs an x86_64 (AMD64) server, not ARM."; exit 1; }
VER=1.13.1
BASE=/opt/judge0
log() { echo -e "\n==> $*"; }

log "1/5 Docker"
apt-get update -y
apt-get install -y ca-certificates curl unzip openssl
command -v docker >/dev/null || curl -fsSL https://get.docker.com | sh
docker compose version >/dev/null 2>&1 || apt-get install -y docker-compose-plugin

log "2/5 cgroup v1 (Judge0 needs it)"
if [ "$(stat -fc %T /sys/fs/cgroup 2>/dev/null)" = "cgroup2fs" ]; then
  if [ -f /root/.judge0-rebooted ]; then
    echo "Still on cgroup v2 after a reboot. Use Ubuntu 22.04 (or 20.04) for this server."; exit 1
  fi
  grep -q 'systemd.unified_cgroup_hierarchy=0' /etc/default/grub || \
    sed -i 's/^GRUB_CMDLINE_LINUX="\(.*\)"/GRUB_CMDLINE_LINUX="\1 systemd.unified_cgroup_hierarchy=0"/' /etc/default/grub
  update-grub
  touch /root/.judge0-rebooted
  echo "Rebooting in 10 seconds. When the server is back: ssh in again and run  bash setup-judge0.sh"
  sleep 10; reboot; exit 0
fi

log "3/5 Download Judge0 $VER"
mkdir -p "$BASE"; cd "$BASE"
if [ ! -d "judge0-v$VER" ]; then
  curl -fsSL -o judge0.zip "https://github.com/judge0/judge0/releases/download/v$VER/judge0-v$VER.zip"
  unzip -q judge0.zip && rm judge0.zip
fi
cd "judge0-v$VER"

log "4/5 Secure configuration"
[ -f "$BASE/.secrets" ] || {
  { echo "PGPASS=$(openssl rand -hex 16)"; echo "REDISPASS=$(openssl rand -hex 16)"; echo "TOKEN=$(openssl rand -hex 24)"; } > "$BASE/.secrets"
  chmod 600 "$BASE/.secrets"
}
. "$BASE/.secrets"
setconf() { # key value
  if grep -qE "^[#[:space:]]*$1=" judge0.conf; then sed -i -E "s|^[#[:space:]]*$1=.*|$1=$2|" judge0.conf; else echo "$1=$2" >> judge0.conf; fi
}
setconf POSTGRES_PASSWORD "$PGPASS"
setconf REDIS_PASSWORD "$REDISPASS"
setconf AUTHN_HEADER "X-Auth-Token"
setconf AUTHN_TOKEN "$TOKEN"
setconf ENABLE_WAIT_RESULT false
setconf ENABLE_COMPILER_OPTIONS false
setconf ENABLE_COMMAND_LINE_ARGUMENTS false
setconf ENABLE_SUBMISSION_DELETE false
setconf MAX_QUEUE_SIZE 200

log "5/5 Start"
docker compose up -d db redis
sleep 10
docker compose up -d

IP=$(curl -fsS https://ifconfig.me || echo YOUR_VPS_IP)
echo "Waiting for Judge0 to answer..."
for i in $(seq 1 40); do
  curl -fsS -H "X-Auth-Token: $TOKEN" "http://localhost:2358/system_info" >/dev/null 2>&1 && break
  sleep 3
done

echo "Smoke test: running print(42) in the sandbox..."
SUB=$(curl -fsS -X POST -H "X-Auth-Token: $TOKEN" -H "Content-Type: application/json" \
  "http://localhost:2358/submissions?base64_encoded=false&wait=false" \
  -d '{"source_code":"print(42)","language_id":71}' | sed -E 's/.*"token":"([^"]+)".*/\1/')
sleep 6
RES=$(curl -fsS -H "X-Auth-Token: $TOKEN" "http://localhost:2358/submissions/$SUB?base64_encoded=false&fields=status,stdout")
echo "$RES"
echo "$RES" | grep -q '"Accepted"' && echo "SANDBOX WORKS" || echo "SANDBOX TEST FAILED - send me this output and: docker compose logs --tail 50 workers"

echo
echo "================ COPY THESE TO YOUR WINDOWS PC ================"
echo "  Judge0Url : http://$IP:2358"
echo "  Token     : $TOKEN"
echo "================================================================"
echo "(the token is also saved in $BASE/.secrets)"

if [ "${TUNNEL:-0}" = "1" ]; then
  log "Free public HTTPS address (Cloudflare quick tunnel)"
  command -v cloudflared >/dev/null 2>&1 || {
    curl -fsSL -o /tmp/cloudflared.deb https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-linux-amd64.deb
    dpkg -i /tmp/cloudflared.deb
  }
  pkill cloudflared 2>/dev/null || true
  nohup cloudflared tunnel --no-autoupdate --url http://localhost:2358 > /var/log/cloudflared.log 2>&1 &
  sleep 15
  TURL=$(grep -o 'https://[a-z0-9-]*\.trycloudflare\.com' /var/log/cloudflared.log | head -1 || true)
  echo
  echo "================ USE THIS ONE (tunnel) ================"
  echo "  Judge0Url : ${TURL:-<not found - run: cat /var/log/cloudflared.log>}"
  echo "  Token     : $TOKEN"
  echo "======================================================="
  echo "The address changes every time the tunnel restarts (VM reboot): run  TUNNEL=1 bash setup-judge0.sh  again, then update the new Judge0 address in your API settings."
fi
