#!/usr/bin/env bash
# Points git at the shared hooks folder (pre-commit runs gitleaks).
set -euo pipefail
cd "$(dirname "$0")/.."
git config core.hooksPath .githooks
chmod +x .githooks/pre-commit
echo "Hooks installed. Commits are now scanned for secrets."
