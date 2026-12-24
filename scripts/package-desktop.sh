#!/usr/bin/env bash
set -euo pipefail

RID="${1:-osx-arm64}"
REPO_ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DESKTOP_DIR="$REPO_ROOT/apps/desktop"
RUNTIME_OUT="$DESKTOP_DIR/runtime"

echo "1. Publishing PocketPilot .NET 10 runtime ($RID)..."
rm -rf "$RUNTIME_OUT"
dotnet publish "$REPO_ROOT/src/PocketPilot.Cli/PocketPilot.Cli.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$RUNTIME_OUT"

echo "2. Building PocketPilot Desktop IDE (Electron + Vite)..."
cd "$DESKTOP_DIR"
npm run typecheck
npm run build

echo "3. Packaging desktop app with electron-builder..."
npx electron-builder

echo "Done! Output available in $DESKTOP_DIR/release"
