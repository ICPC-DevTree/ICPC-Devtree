#!/usr/bin/env bash
# Installs Judge0 v1.13.1 (code-execution sandbox for the contest arena) on a FRESH Ubuntu 22.04 x86_64 VPS.
#   1) ssh root@YOUR_VPS_IP
#   2) bash setup-judge0.sh          (it may reboot the server once - just ssh in again and re-run the same command)
#   Free home-lab mode (VirtualBox VM, no public IP):  TUNNEL=1 bash setup-judge0.sh   -> prints a free https://...trycloudflare.com address
# Judge0 listens on 127.0.0.1 only (BIND_ADDR). Reach it from your PC through an SSH tunnel, the Cloudflare tunnel (TUNNEL=1),
# or a private interface you choose yourself (BIND_ADDR=10.x.x.x). Never publish port 2358 to the internet: it executes code.
set -euo pipefail
umask 077
[ "$(id -u)" = 0 ] || { echo "Run as root (sudo -i)"; exit 1; }
[ "$(uname -m)" = x86_64 ] || { echo "This needs an x86_64 (AMD64) server, not ARM."; exit 1; }
VER=1.13.1
# sha256 of judge0-v1.13.1.zip and of the cloudflared .deb below; a mismatch aborts the install.
JUDGE0_ZIP_SHA256=d83f002c98f2c3935fc4fec3abcb863191e7c863ffcd202401d03a8f7e1fa513
CLOUDFLARED_VER=2025.2.1
CLOUDFLARED_SHA256=a78ea7f368adb120273f10ea63e328524e3e541979facaa725bb783a1b7bc62c
BIND_ADDR="${BIND_ADDR:-127.0.0.1}"
BASE=/opt/judge0
log() { echo -e "\n==> $*"; }

log "1/5 Docker"
apt-get update -y
apt-get install -y ca-certificates curl unzip openssl
if ! command -v docker >/dev/null; then
  # Docker's signed apt repository instead of piping a remote script into a root shell.
  install -m 0755 -d /etc/apt/keyrings
  curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
  chmod a+r /etc/apt/keyrings/docker.asc
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $(. /etc/os-release && echo "$VERSION_CODENAME") stable" > /etc/apt/sources.list.d/docker.list
  apt-get update -y
  apt-get install -y docker-ce docker-ce-cli containerd.io docker-compose-plugin
fi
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
  curl -fsSL --proto '=https' --tlsv1.2 -o judge0.zip "https://github.com/judge0/judge0/releases/download/v$VER/judge0-v$VER.zip"
  echo "$JUDGE0_ZIP_SHA256  judge0.zip" | sha256sum -c - || { echo "Checksum of the Judge0 download does not match - aborting."; rm -f judge0.zip; exit 1; }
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
setconf ENABLE_BATCHED_SUBMISSIONS false
setconf ENABLE_CALLBACKS false
setconf ENABLE_ADDITIONAL_FILES false
setconf ALLOW_ENABLE_NETWORK false
setconf ENABLE_NETWORK false
setconf JUDGE0_TELEMETRY_ENABLE false
setconf MAX_NUMBER_OF_RUNS 1
chmod 600 judge0.conf   # holds the DB/Redis passwords and the API token

# The stock compose file publishes 2358 on every interface. Bind it to BIND_ADDR (loopback by default) instead.
sed -i -E "s|^([[:space:]]*-[[:space:]]*)\"?([0-9.]+:)?2358:2358\"?[[:space:]]*$|\1\"${BIND_ADDR}:2358:2358\"|" docker-compose.yml
grep -q "\"${BIND_ADDR}:2358:2358\"" docker-compose.yml || { echo "Could not restrict port 2358 to ${BIND_ADDR} in docker-compose.yml - aborting rather than exposing Judge0."; exit 1; }

log "5/5 Start"
docker compose up -d db redis
sleep 10
docker compose up -d

IP=$(curl -fsS --max-time 10 https://ifconfig.me || echo YOUR_VPS_IP)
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
if [ "$BIND_ADDR" = "127.0.0.1" ]; then
  echo "  Judge0 listens on the server's loopback only (not reachable from the internet)."
  echo "  1) On your PC keep this open:   ssh -N -L 2358:127.0.0.1:2358 root@$IP"
  echo "  2) Judge0Url : http://127.0.0.1:2358"
else
  echo "  Judge0Url : http://$BIND_ADDR:2358   (only use this over a private network / VPN; the token is sent unencrypted)"
fi
echo "  Token     : $TOKEN"
echo "================================================================"
echo "(the token is also saved in $BASE/.secrets, readable by root only)"

if [ "${TUNNEL:-0}" = "1" ]; then
  log "Free public HTTPS address (Cloudflare quick tunnel)"
  command -v cloudflared >/dev/null 2>&1 || {
    CF_DEB=$(mktemp --suffix=.deb)
    curl -fsSL --proto '=https' --tlsv1.2 -o "$CF_DEB" "https://github.com/cloudflare/cloudflared/releases/download/$CLOUDFLARED_VER/cloudflared-linux-amd64.deb"
    echo "$CLOUDFLARED_SHA256  $CF_DEB" | sha256sum -c - || { echo "Checksum of the cloudflared download does not match - aborting."; rm -f "$CF_DEB"; exit 1; }
    dpkg -i "$CF_DEB"; rm -f "$CF_DEB"
  }
  pkill cloudflared 2>/dev/null || true
  nohup cloudflared tunnel --no-autoupdate --url "http://127.0.0.1:2358" > /var/log/cloudflared.log 2>&1 &
  sleep 15
  TURL=$(grep -o 'https://[a-z0-9-]*\.trycloudflare\.com' /var/log/cloudflared.log | head -1 || true)
  echo
  echo "================ USE THIS ONE (tunnel) ================"
  echo "  Judge0Url : ${TURL:-<not found - run: cat /var/log/cloudflared.log>}"
  echo "  Token     : $TOKEN"
  echo "======================================================="
  echo "The address changes every time the tunnel restarts (VM reboot): run  TUNNEL=1 bash setup-judge0.sh  again and re-run enable-arena.ps1."
fi
