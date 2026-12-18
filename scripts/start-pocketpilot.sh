#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

if [[ -x "publish/PocketPilot" ]]; then
  exec ./publish/PocketPilot "$@"
elif [[ -x "bin/Release/net10.0/PocketPilot" ]]; then
  exec ./bin/Release/net10.0/PocketPilot "$@"
elif command -v dotnet >/dev/null 2>&1; then
  exec dotnet run -- "$@"
else
  echo "PocketPilot binary not found and dotnet is not installed." >&2
  echo "Run scripts/publish.sh on a machine with the .NET 10 SDK, or download a release build." >&2
  exit 1
fi
