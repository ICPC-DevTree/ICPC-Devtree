#!/usr/bin/env bash
# One-time setup of a fresh Ubuntu 22.04/24.04 VPS. Run as root:  sudo bash scripts/vps-setup.sh
# Installs Docker, opens ONLY ssh/http/https in the firewall, and creates deploy/.env with random secrets.
set -euo pipefail
[[ $EUID -eq 0 ]] || { echo "run as root (sudo)"; exit 1; }
cd "$(dirname "$0")/.."

apt-get update -y && apt-get install -y ca-certificates curl ufw openssl
command -v docker >/dev/null || curl -fsSL https://get.docker.com | sh

ufw default deny incoming && ufw default allow outgoing
ufw allow 22/tcp && ufw allow 80/tcp && ufw allow 443/tcp
ufw --force enable
# Docker publishes ports by editing iptables directly, which bypasses ufw. That is why compose publishes
# ONLY caddy's 80/443 and nothing else (SQL Server has no ports: -> unreachable from outside).

env=deploy/.env
if [[ -f $env ]]; then echo "$env exists - leaving it alone"; exit 0; fi
rnd() { openssl rand -base64 48 | tr -d '/+=\n' | cut -c1-24; }
pw() { echo "Aa1-$(rnd)"; }   # satisfies SQL Server's complexity rules; no ' " ; $ characters
read -rp "Domain name pointing at this server (e.g. devtree.example.com): " domain
read -rp "Admin email (becomes Admin after confirming it): " admin
umask 077
cat > $env <<ENV
COMPOSE_FILE=docker-compose.yml
MSSQL_SA_PASSWORD=$(pw)
APP_DB_PASSWORD=$(pw)
MIGRATOR_DB_PASSWORD=$(pw)
BACKUP_DB_PASSWORD=$(pw)
SITE_ADDRESS=$domain
HTTP_PORT=80
HTTPS_PORT=443
PUBLIC_URL=https://$domain
ADMIN_EMAIL=$admin
SMTP_HOST=
SMTP_PORT=587
SMTP_USER=
SMTP_PASSWORD=
SMTP_FROM=
LLM_PROVIDER=gemini
GEMINI_API_KEY=
GROQ_API_KEY=
ENV
echo "Created $env (mode 600). Edit it to add SMTP_* (required) and your free Gemini/Groq key."
