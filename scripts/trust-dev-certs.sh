#!/usr/bin/env bash
set -euo pipefail

export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:/usr/lib/ssl/certs"

if ! dotnet dev-certs https --check --trust >/dev/null 2>&1; then
  dotnet dev-certs https --trust
fi
