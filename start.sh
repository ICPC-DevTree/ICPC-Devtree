#!/usr/bin/env bash
# ICPC-DevTree: one script that checks security, installs what is missing, asks for what it needs,
# builds and starts everything, then verifies it.
#   Local (Linux/macOS/WSL):  bash start.sh
#   Server (Ubuntu VPS):      sudo bash start.sh
#   Security checks only:     bash start.sh --check
#   Ask the questions again:  bash start.sh --reset
# Secrets are written ONLY to deploy/.env (git-ignored, mode 600). Nothing secret goes into the code.
set -euo pipefail
cd "$(dirname "$0")"
ROOT=$PWD
ENV="$ROOT/deploy/.env"
CHECK_ONLY=0; RESET=0
for a in "$@"; do case $a in --check) CHECK_ONLY=1;; --reset) RESET=1;; esac; done

c() { printf '\033[%sm%s\033[0m\n' "$1" "$2"; }
step() { c "1;36" $'\n'"== $1"; }
ok()   { c "32" "  OK   $1"; }
warn() { c "33" "  WARN $1"; }
die()  { c "1;31" "  ERROR $1" >&2; exit 1; }
ask()  { local v; read -rp "$1${2:+ [$2]}: " v; echo "${v:-${2:-}}"; }
# Secret prompt: hidden input; rejects characters that break .env / SQL (' " $ ; # ` \ and spaces).
asks() {
  local v
  while true; do
    read -rsp "$1 (hidden, Enter to skip): " v; echo >&2
    [[ -z $v ]] && { echo ""; return; }
    if [[ $v =~ [\'\"\$\;\#\`\\[:space:]] ]]; then warn "That value has a character this file cannot store safely (quote, \$ ; # \` \\ or space). Try again." >&2; else echo "$v"; return; fi
  done
}
rnd() { openssl rand -base64 48 | tr -d '/+=\n' | cut -c1-24; }
pw()  { echo "Aa1-$(rnd)"; }

# ------------------------------------------------------------------ 1. security preflight
step "1/6 Security checks"
fail=0
# a) .gitignore must cover secret files
for p in ".env" "appsettings.Secrets.json" "*.pem" "*.key" "*.license"; do
  grep -qxF "$p" .gitignore || { warn ".gitignore is missing '$p' - adding it"; echo "$p" >> .gitignore; }
done
ok ".gitignore covers secret files"
# b) scan the code for anything that looks like a real secret
PAT='(api[_-]?key|secret|token|password|passwd)[[:space:]]*[:=][[:space:]]*["'"'"']?[A-Za-z0-9/+_-]{16,}|AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{30,}|sk-[A-Za-z0-9]{20,}|-----BEGIN [A-Z ]*PRIVATE KEY|[0-9]{8,10}:AA[A-Za-z0-9_-]{30,}'
hits=$(grep -rIniE "$PAT" . --exclude-dir=node_modules --exclude-dir=.git --exclude-dir=wwwroot --exclude-dir=bin --exclude-dir=obj --exclude-dir=dist --exclude-dir=backups \
        --exclude=package-lock.json --exclude=.env --exclude='.env.*' --exclude=appsettings.Secrets.json --exclude=start.sh || true)
if [[ -n $hits ]]; then c "1;31" "  Possible secrets in the code (move them to deploy/.env, then rotate them):"; echo "$hits" | cut -c1-160 | sed 's/^/    /'; fail=1
else ok "no secrets found in the code"; fi
# c) git: nothing secret tracked, hook installed, history scan
if [[ -d .git ]] && command -v git >/dev/null; then
  tracked=$(git ls-files | grep -E '(^|/)\.env$|appsettings\.Secrets\.json$|\.pem$|\.key$|\.pfx$|\.license$' || true)
  if [[ -n $tracked ]]; then c "1;31" "  These secret files are tracked by git (run: git rm --cached <file>, then rotate the secrets):"; echo "$tracked" | sed 's/^/    /'; fail=1
  else ok "no secret file is tracked by git"; fi
  bash scripts/install-hooks.sh >/dev/null 2>&1 && ok "pre-commit secret scanner installed (needs gitleaks to commit)" || warn "could not install the git hook"
  if command -v gitleaks >/dev/null; then gitleaks detect --source . --redact --no-banner >/dev/null 2>&1 && ok "gitleaks: git history is clean" || { c "1;31" "  gitleaks found secrets in git history - rotate them"; fail=1; }
  else warn "gitleaks is not installed, so commits will be blocked until you install it (https://github.com/gitleaks/gitleaks#installing). CI also scans every push."; fi
else warn "not a git repository yet. After 'git init', run this script again so the hook is installed. Never run 'git add -f' on .env."; fi
[[ $fail -eq 0 ]] || die "fix the problems above, then run again"
[[ $CHECK_ONLY -eq 1 ]] && { c "1;32" $'\nSecurity checks passed.'; exit 0; }

# ------------------------------------------------------------------ 2. mode + tools
step "2/6 Tools"
if [[ -f $ENV && $RESET -eq 0 ]]; then
  mode=$(grep -q '^COMPOSE_FILE=docker-compose.yml' "$ENV" && echo 1 || echo 2)
else
  echo "  1) Server - Ubuntu VPS with a domain and automatic HTTPS"
  echo "  2) Local  - this computer, http://localhost:8080 (only you can open it)"
  mode=$(ask "Choose" "2"); [[ $mode == 1 || $mode == 2 ]] || die "choose 1 or 2"
fi
SUDO=""; [[ $EUID -eq 0 ]] || SUDO="sudo"
[[ $mode == 1 && $EUID -ne 0 ]] && die "server mode needs root: sudo bash start.sh"
if ! command -v docker >/dev/null || ! docker compose version >/dev/null 2>&1; then
  [[ $(uname) == Darwin ]] && die "install Docker Desktop (https://www.docker.com/products/docker-desktop), open it, then run this again"
  command -v curl >/dev/null || $SUDO apt-get install -y curl
  curl -fsSL https://get.docker.com | $SUDO sh
fi
command -v openssl >/dev/null || $SUDO apt-get install -y openssl
DC="docker compose"
docker info >/dev/null 2>&1 || { $SUDO docker info >/dev/null 2>&1 && DC="$SUDO docker compose" || die "Docker is installed but not running. Start it and run again."; }
ok "Docker is ready"
if [[ $mode == 1 ]]; then
  command -v ufw >/dev/null || apt-get install -y ufw
  ufw default deny incoming >/dev/null; ufw default allow outgoing >/dev/null
  ufw allow 22/tcp >/dev/null; ufw allow 80/tcp >/dev/null; ufw allow 443/tcp >/dev/null; ufw --force enable >/dev/null
  ok "firewall: only ports 22, 80, 443 are open"
fi

# ------------------------------------------------------------------ 3. settings (secrets)
step "3/6 Settings (stored only in deploy/.env)"
if [[ -f $ENV && $RESET -eq 0 ]]; then
  ok "using your existing deploy/.env (run with --reset to answer the questions again)"
else
  [[ -f $ENV ]] && cp "$ENV" "$ENV.bak.$(date +%s)" && warn "old file saved as deploy/.env.bak.* (also git-ignored; delete it when you no longer need it)"
  if [[ $mode == 1 ]]; then
    DOMAIN=$(ask "Domain that already points at this server (e.g. devtree.example.com)"); [[ -n $DOMAIN ]] || die "a domain is required"
  fi
  ADMIN=$(ask "Your email (this account becomes Admin)"); [[ -n $ADMIN ]] || die "an admin email is required"
  SMTP_HOST=""; SMTP_PORT=587; SMTP_USER=""; SMTP_PASSWORD=""; SMTP_FROM=""
  if [[ $mode == 1 ]]; then
    echo "  The server needs SMTP to email confirmation links (free: Brevo, or a Gmail app password)."
    SMTP_HOST=$(ask "SMTP host (e.g. smtp-relay.brevo.com)"); [[ -n $SMTP_HOST ]] || die "SMTP host is required on a server"
    SMTP_PORT=$(ask "SMTP port" "587"); SMTP_USER=$(ask "SMTP user"); SMTP_PASSWORD=$(asks "SMTP password"); SMTP_FROM=$(ask "Send emails from" "$ADMIN")
  fi
  echo "  Optional AI explanations: a FREE key from https://aistudio.google.com/apikey (Gemini) or https://console.groq.com/keys (Groq). Enter skips."
  GEMINI=$(asks "Gemini API key"); GROQ=""; [[ -z $GEMINI ]] && GROQ=$(asks "Groq API key")
  SERP=$(asks "SerpApi key for the learning-resources button (https://serpapi.com/manage-api-key)")
  TG_TOKEN=""; TG_USER=""
  if [[ $mode == 1 && $(ask "Enable the Telegram daily bot? (y/n)" "n") == y ]]; then
    TG_TOKEN=$(asks "Bot token from @BotFather"); TG_USER=$(ask "Bot username (without @)")
  fi
  if [[ $mode == 1 ]]; then BIND=0.0.0.0; SITE=$DOMAIN; URL="https://$DOMAIN"; HP=80; HSP=443; CF="COMPOSE_FILE=docker-compose.yml"
  else BIND=127.0.0.1; SITE=":80"; URL="http://localhost:8080"; HP=8080; HSP=8443; CF="# COMPOSE_FILE unset: local development mode"; fi
  umask 077
  cat > "$ENV" <<ENVFILE
$CF
MSSQL_SA_PASSWORD=$(pw)
APP_DB_PASSWORD=$(pw)
MIGRATOR_DB_PASSWORD=$(pw)
BACKUP_DB_PASSWORD=$(pw)
BIND_ADDR=$BIND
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
GEMINI_API_KEY=${GEMINI:-}
GROQ_API_KEY=${GROQ:-}
SERPAPI_KEY=${SERP:-}
TELEGRAM_ENABLED=$([[ -n $TG_TOKEN ]] && echo true || echo false)
TELEGRAM_BOT_TOKEN=$TG_TOKEN
TELEGRAM_BOT_USERNAME=$TG_USER
TELEGRAM_WEBHOOK_SECRET=$(openssl rand -hex 24)
ENVFILE
  chmod 600 "$ENV"
  ok "written to deploy/.env (readable only by you, git-ignored, random database passwords)"
  echo "  To add or change a key later: edit deploy/.env, then run  bash start.sh  again. Never paste keys in the code, chat or GitHub."
fi

# ------------------------------------------------------------------ 4. build + start
step "4/6 Building and starting (the first time takes several minutes)"
# Reuse a SQL Server image that is already on this computer (any tag) instead of downloading one.
LOCAL_IMG=$(${DC%compose}images mcr.microsoft.com/mssql/server --format '{{.Repository}}:{{.Tag}}' 2>/dev/null | grep -v '<none>' || true)
if [[ -n $LOCAL_IMG ]]; then
  PICK=$(grep -m1 ':2022-latest$' <<<"$LOCAL_IMG" || head -n1 <<<"$LOCAL_IMG")
  sed -i '/^MSSQL_IMAGE=/d' "$ENV"; echo "MSSQL_IMAGE=$PICK" >> "$ENV"
  ok "SQL Server image already on this computer, will not download: $PICK"
  [[ $PICK == *2022* || $PICK == *2025* ]] || warn "this is an older SQL Server image; if the database step fails with 'sqlcmd not found', delete MSSQL_IMAGE from deploy/.env to let it download the 2022 image"
else
  sed -i '/^MSSQL_IMAGE=/d' "$ENV"
  got=0
  for t in 1 2 3; do
    echo "  Downloading SQL Server image (attempt $t of 3, about 460 MB)..."
    if ${DC%compose}pull mcr.microsoft.com/mssql/server:2022-latest; then got=1; break; fi; sleep 5
  done
  [[ $got -eq 1 ]] || die "could not download the SQL Server image. If Docker crashed (containerd/WSL errors): restart Docker, turn off 'Use containerd for pulling and storing images' in its settings, or reset it to factory defaults, then run again."
fi
cd deploy
mkdir -p backups
$DC build
$DC up -d mssql
$DC run --rm migrate
$DC up -d
echo -n "  Waiting for services to become healthy"
for _ in $(seq 1 72); do
  bad=$($DC ps --format '{{.Name}} {{.Health}}' | awk '$2!="" && $2!="healthy"' | wc -l)
  [[ $bad -eq 0 ]] && break; echo -n "."; sleep 5
done; echo
$DC ps
[[ $bad -eq 0 ]] || { $DC logs --tail 40 api; die "some services are not healthy - see the log above"; }

# ------------------------------------------------------------------ 5. verify
step "5/6 Verifying"
URL=$(grep '^PUBLIC_URL=' "$ENV" | cut -d= -f2-)
LOCAL="http://localhost:$(grep '^HTTP_PORT=' "$ENV" | cut -d= -f2)"; [[ $mode == 1 ]] && LOCAL="$URL"
code=$(curl -s -o /dev/null -w '%{http_code}' "$LOCAL/health/ready" 2>/dev/null || true)
[[ $code == 200 ]] && ok "site answers ($LOCAL/health/ready = 200)" || warn "health check returned $code"
hdr=$(curl -sI "$LOCAL/" || true)
for h in x-content-type-options x-frame-options content-security-policy; do
  grep -qi "^$h:" <<<"$hdr" && ok "security header present: $h" || warn "security header missing: $h"
done
exposed=$(docker ps --format '{{.Names}}|{{.Ports}}' | grep -- '->' | grep -v caddy || true)
[[ -z $exposed ]] && ok "only Caddy is reachable from outside Docker (database and graph are internal)" || { warn "these containers publish ports:"; echo "$exposed" | sed 's/^/    /'; }
if [[ -d ../.git ]]; then git -C .. check-ignore -q deploy/.env && ok "deploy/.env is ignored by git" || warn "deploy/.env is NOT ignored by git"; fi

# ------------------------------------------------------------------ 6. first login
step "6/6 First login"
ADMIN=$(grep '^ADMIN_EMAIL=' "$ENV" | cut -d= -f2-)
echo "  1) Open $URL and sign up with  $ADMIN  (this email becomes Admin)."
if [[ -z $(grep '^SMTP_HOST=' "$ENV" | cut -d= -f2-) ]]; then
  read -rp "  2) Press Enter after you signed up and I will show the confirmation link (or type s to skip): " r
  [[ ${r:-} == s ]] || $DC logs api 2>&1 | grep -i "EMAIL to" | tail -3 || echo "  (no email line yet - sign up first, then run: cd deploy && docker compose logs api | grep -i 'EMAIL to')"
else echo "  2) Open the confirmation email we sent you."; fi
echo "  3) Sign in, open Problems, press 'Import ICPC/ECPC list'."
echo "  Demo accounts (optional, after the import):  cd deploy && $DC run --rm -e Demo__Allow=true seed-demo"
echo "  Backups run nightly. Prove a restore works:  ./scripts/restore-test.sh"
c "1;32" $'\nDone. Open '"$URL"
