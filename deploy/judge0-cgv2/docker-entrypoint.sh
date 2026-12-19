#!/bin/bash
set -e

sudo mkdir -p /run/isolate/locks
if [ "${1:-}" = "./scripts/workers" ]; then
  sudo /usr/local/sbin/configure-isolate-cgroups
else
  sudo /usr/local/sbin/isolate-cg-keeper &
fi
sudo cron
exec "$@"
