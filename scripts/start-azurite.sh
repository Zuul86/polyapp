#!/usr/bin/env bash
set -euo pipefail

AZURITE_DIR="/tmp/azurite"
mkdir -p "$AZURITE_DIR"

if ! command -v azurite >/dev/null 2>&1; then
  npm install -g azurite
fi

is_listening() {
  (echo >/dev/tcp/127.0.0.1/10000) >/dev/null 2>&1
}

if ! is_listening; then
  setsid azurite --silent --location "$AZURITE_DIR" --debug "$AZURITE_DIR/debug.log" </dev/null >/dev/null 2>&1 &
  for _ in $(seq 1 50); do
    if is_listening; then
      break
    fi
    sleep 0.2
  done
fi

if ! is_listening; then
  echo "ERROR: Azurite failed to start on 127.0.0.1:10000. Check $AZURITE_DIR/debug.log." >&2
  exit 1
fi

echo "Azurite running on 127.0.0.1:10000"
