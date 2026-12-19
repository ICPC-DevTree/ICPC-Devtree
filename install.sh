#!/usr/bin/env bash
# ICPC-DevTree - one command installer.
#   Server (Ubuntu VPS, real domain + HTTPS):   sudo bash install.sh
#   Your own computer (Linux/macOS/WSL):         bash install.sh
# It asks for what it needs, then does every step in order. Safe to run again: it keeps an existing deploy/.env.
set -euo pipefail
cd "$(dirname "$0")"
ROOT=$PWD
step() { printf '\n\033[1;36m[%s/%s] %s\033[0m\n' "$1" "$TOTAL" "$2"; }
die()  { printf '\033[1;31mERROR: %s\033[0m\n' "$*" >&2; exit 1; }
ask()  { local v; read -rp "$1${2:+ [$2]}: " v; echo "${v:-${2:-}}"; }     # ask "question" "default"
asks() { local v; read -rsp "$1 (hidden, Enter to skip): " v; echo >&2; echo "$v"; }
rnd()  { openssl rand -base64 48 | tr -d '/+=\n' | cut -c1-24; }
pw()   { echo "Aa1-$(rnd)"; }   # strong, and free of the characters SQL Server init rejects: ' " ; $

TOTAL=8
echo "=== ICPC-DevTree installer ==="
echo "  1) Server  - Ubuntu VPS, own domain, automatic HTTPS (assumes SSH on port 22)"
echo "  2) Local   - run on this computer at http://localhost:8080"
mode=$(ask "Choose" "1")
[[ $mode == 1 || $mode == 2 ]] || die "choose 1 or 2"
SUDO=""; [[ $EUID -eq 0 ]] || SUDO="sudo"
if [[ $mode == 1 && $EUID -ne 0 ]]; then die "server mode needs root: run  sudo bash install.sh"; fi

# ---------- 1. questions (all of them up front, then no more interruptions) ----------
step 1 "A few questions"
ENV="$ROOT/deploy/.env"
if [[ -f $ENV ]]; then
  echo "Found $ENV - keeping your existing settings (delete it to answer the questions again)."
  KEEP=1
else
  KEEP=0
  if [[ $mode == 1 ]]; then
    DOMAIN=$(ask "Domain that already points at this server (e.g. devtree.example.com)")
    [[ -n $DOMAIN ]] || die "a domain is required in server mode"
    ADMIN=$(ask "Your email (it becomes the Admin account)")
    [[ -n $ADMIN ]] || die "an admin email is required"
    echo "SMTP is required on a server (to email confirmation links). A free option: Brevo or Gmail app-password."
    SMTP_HOST=$(ask "SMTP host (e.g. smtp-relay.brevo.com)"); [[ -n $SMTP_HOST ]] || die "SMTP host is required in server mode"
    SMTP_PORT=$(ask "SMTP port" "587")
    SMTP_USER=$(ask "SMTP user")
    SMTP_PASSWORD=$(asks "SMTP password")
    SMTP_FROM=$(ask "Send emails from" "$ADMIN")
  else
    DOMAIN=""; ADMIN=$(ask "Your email (becomes Admin; confirmation links are printed in the logs)" "admin@example.com")
    SMTP_HOST=""; SMTP_PORT=587; SMTP_USER=""; SMTP_PASSWORD=""; SMTP_FROM=""
  fi
  echo "AI explanations need a FREE key from aistudio.google.com (Gemini) or console.groq.com (Groq). Enter skips it."
  GEMINI=$(asks "Gemini API key"); GROQ=""
  [[ -z $GEMINI ]] && GROQ=$(asks "Groq API key")
  TG_TOKEN=""; TG_USER=""
  if [[ $(ask "Enable the Telegram daily bot? (y/n)" "n") == y ]]; then
    TG_TOKEN=$(asks "Telegram bot token from @BotFather"); TG_USER=$(ask "Bot username (without @)")
  fi
  LOAD_DEMO=$(ask "Create demo accounts (coach + students) after install? (y/n)" "y")
fi

# ---------- 2. Docker ----------
step 2 "Docker"
if ! command -v docker >/dev/null || ! docker compose version >/dev/null 2>&1; then
  command -v curl >/dev/null || $SUDO apt-get install -y curl
  [[ $mode == 1 ]] || echo "Installing Docker needs sudo (Linux only; on macOS/Windows install Docker Desktop and run again)."
  curl -fsSL https://get.docker.com | $SUDO sh
fi
docker info >/dev/null 2>&1 || { [[ -n $SUDO ]] && DOCKER="$SUDO docker" || die "Docker is installed but not running"; }
DC="docker compose"; [[ -n ${DOCKER:-} ]] && DC="$SUDO docker compose"
command -v openssl >/dev/null || { $SUDO apt-get install -y openssl; }
echo "Docker OK."

# ---------- 3. Firewall (server only) ----------
step 3 "Firewall"
if [[ $mode == 1 ]]; then
  command -v ufw >/dev/null || apt-get install -y ufw
  ufw default deny incoming; ufw default allow outgoing
  ufw allow 22/tcp; ufw allow 80/tcp; ufw allow 443/tcp
  ufw --force enable
  echo "Only ports 22, 80, 443 are open. SQL Server is on an internal Docker network with no published port."
else echo "Skipped (local mode)."; fi

# ---------- 4. Settings file ----------
step 4 "Writing deploy/.env (random passwords)"
if [[ $KEEP == 0 ]]; then
  umask 077
  if [[ $mode == 1 ]]; then SITE=$DOMAIN; URL="https://$DOMAIN"; HP=80; HSP=443; CF="COMPOSE_FILE=docker-compose.yml"
  else SITE=":80"; URL="http://localhost:8080"; HP=8080; HSP=8443; CF=""; fi
  cat > "$ENV" <<ENVFILE
$CF
MSSQL_SA_PASSWORD=$(pw)
APP_DB_PASSWORD=$(pw)
MIGRATOR_DB_PASSWORD=$(pw)
BACKUP_DB_PASSWORD=$(pw)
SITE_ADDRESS=$SITE
HTTP_PORT=$HP
HTTPS_PORT=$HSP
PUBLIC_URL=$URL
ADMIN_EMAIL=$ADMIN
SMTP_HOST=$SMTP_HOST
SMTP_PORT=$SMTP_PORT
SMTP_USER=$SMTP_USER
SMTP_PASSWORD=$SMTP_PASSWORD
SMTP_FROM=$SMTP_FROM
LLM_PROVIDER=$([[ -n $GROQ ]] && echo groq || echo gemini)
GEMINI_API_KEY=$GEMINI
GROQ_API_KEY=$GROQ
TELEGRAM_ENABLED=$([[ -n $TG_TOKEN ]] && echo true || echo false)
TELEGRAM_BOT_TOKEN=$TG_TOKEN
TELEGRAM_BOT_USERNAME=$TG_USER
TELEGRAM_WEBHOOK_SECRET=$(openssl rand -hex 24)
ENVFILE
  chmod 600 "$ENV"
  echo "Written (readable only by you). Never commit it - it is already git-ignored."
else echo "Kept the existing file."; LOAD_DEMO=${LOAD_DEMO:-n}; fi

# ---------- 5. Database migration files ----------
step 5 "Database migration"
if ls api/src/DevTree.Infrastructure/Persistence/Migrations/*.cs >/dev/null 2>&1; then
  echo "Migration already exists."
else
  echo "No migration yet - generating InitialCreate (uses a Docker .NET SDK container, takes a few minutes)."
  $SUDO bash scripts/add-migration.sh InitialCreate
fi

# ---------- 6. Build + database ----------
step 6 "Building images and starting the database"
cd deploy
$DC build
$DC up -d mssql
$DC run --rm migrate

# ---------- 7. Start everything ----------
step 7 "Starting the site"
$DC up -d
echo -n "Waiting for services to become healthy"
for _ in $(seq 1 60); do
  bad=$($DC ps --format '{{.Name}} {{.Health}}' | awk '$2!="" && $2!="healthy"' | wc -l)
  [[ $bad -eq 0 ]] && break; echo -n "."; sleep 5
done; echo
$DC ps

# ---------- 8. Demo data (optional) ----------
step 8 "Demo data"
if [[ ${LOAD_DEMO:-n} == y ]]; then
  echo "The demo needs the problem library, which only the Admin can import. So: (1) open the site, sign up with $(grep ^ADMIN_EMAIL $ENV | cut -d= -f2), confirm the email,"
  echo "(2) sign in and import the library (POST /api/admin/import/curated, or the admin import in the app), (3) then run:"
  echo "    cd deploy && $DC run --rm -e Demo__Allow=true seed-demo"
else echo "Skipped."; fi

url=$(grep ^PUBLIC_URL $ENV | cut -d= -f2)
printf '\n\033[1;32mDone.\033[0m Open %s\n' "$url"
[[ $mode == 2 ]] && echo "Confirmation emails are printed here:  cd deploy && docker compose logs api | grep -i 'EMAIL to'"
echo "Backups: nightly automatically. Prove a restore works:  ./scripts/restore-test.sh"
