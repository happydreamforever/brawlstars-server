#!/bin/bash
# Live-test launcher: client in Chrome on Xvfb :90 against the local .NET server.
# Usage: browser-launch.sh [url]
set -u
URL="${1:-http://127.0.0.1:8187/}"
export DISPLAY=:90

# fresh profile per run
PROFILE=$(mktemp -d /tmp/brawl-chrome.XXXXXX)

google-chrome \
  --user-data-dir="$PROFILE" \
  --no-first-run --no-default-browser-check \
  --disable-background-timer-throttling \
  --disable-renderer-backgrounding \
  --disable-backgrounding-occluded-windows \
  --autoplay-policy=no-user-gesture-required \
  --window-size=1280,720 --window-position=0,0 \
  --disable-gpu --enable-unsafe-swiftshader \
  --use-gl=angle --use-angle=swiftshader \
  --no-sandbox \
  "$URL" > "$PROFILE/chrome.log" 2>&1 &

echo "chrome_pid=$!"
echo "profile=$PROFILE"
