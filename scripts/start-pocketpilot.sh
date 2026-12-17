#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

if [[ -x "publish/PocketPilot" ]]; then
  exec ./publish/PocketPilot "$@"
else
  exec dotnet run -- "$@"
fi
