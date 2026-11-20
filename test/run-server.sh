#!/bin/bash
# Run the brawl server for live tests with canonical repo-root paths.
set -eu
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
mkdir -p "$ROOT/run" "$ROOT/data" "$ROOT/wwwroot"
cd "$ROOT"
exec /home/dev/tools/dotnet/dotnet31 \
  "$ROOT/src/BrawlServer/bin/Release/netcoreapp3.1/BrawlServer.dll" \
  --urls "${BRAWL_URL:-http://127.0.0.1:8187}" \
  --Wwwroot "$ROOT/wwwroot" \
  --DataDir "$ROOT/data" \
  >> "$ROOT/run/server.log" 2>&1
