#!/usr/bin/env bash
set -u

missing_required=0

check_cmd() {
  local name="$1"
  local required="$2"
  shift 2

  if command -v "$name" >/dev/null 2>&1; then
    local ver
    ver="$("$@" 2>&1 | head -n 1)"
    printf "%-10s %s\n" "$name:" "$ver"
    return 0
  else
    if [[ "$required" == "true" ]]; then
      printf "%-10s MISSING (required)\n" "$name:"
      missing_required=1
    else
      printf "%-10s MISSING (optional)\n" "$name:"
    fi
    return 1
  fi
}

if command -v dotnet >/dev/null 2>&1; then
  dotnet_ver="$(dotnet --version 2>&1 | head -n 1)"
  if dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
    printf "%-10s %s (.NET 10 SDK found)\n" "dotnet:" "$dotnet_ver"
  else
    printf "%-10s %s (MISSING .NET 10 SDK - required)\n" "dotnet:" "$dotnet_ver"
    missing_required=1
  fi
else
  printf "%-10s MISSING (required)\n" "dotnet:"
  missing_required=1
fi

check_cmd node true node --version || true
check_cmd npm true npm --version || true

if command -v func >/dev/null 2>&1; then
  func_ver="$(func --version 2>&1 | head -n 1)"
  if [[ "$func_ver" == 4.* ]]; then
    printf "%-10s %s\n" "func:" "$func_ver"
  else
    printf "%-10s %s (expected v4.x - required)\n" "func:" "$func_ver"
    missing_required=1
  fi
else
  printf "%-10s MISSING (required)\n" "func:"
  missing_required=1
fi

check_cmd azurite true azurite --version || true
check_cmd git true git --version || true
check_cmd az false az version --output tsv --query '"azure-cli"' || true
check_cmd gh false gh --version || true

if [[ "$missing_required" -ne 0 ]]; then
  echo "" >&2
  echo "One or more required tools are missing. See docs/setup-linux.md." >&2
  exit 1
fi

echo ""
echo "All required tools are installed."
