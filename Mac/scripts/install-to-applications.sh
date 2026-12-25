#!/bin/sh
# Replaces /Applications/Scrinium.app with dist/Scrinium.app (build it first with publish-macos-app.sh --release)
# and reopens it. A running copy is asked to quit and killed if it has not quit after 10 s.
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd -P)
source_app="$project_root/dist/Scrinium.app"
target_app="/Applications/Scrinium.app"
binary_pattern="$target_app/Contents/MacOS/"

[ -d "$source_app" ] || { echo "No existe $source_app: ejecuta antes scripts/publish-macos-app.sh --release" >&2; exit 1; }

if pgrep -f "$binary_pattern" >/dev/null; then
  osascript -e 'tell application id "com.rfog.Scrinium" to quit' >/dev/null 2>&1 || true
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    pgrep -f "$binary_pattern" >/dev/null || break
    sleep 1
  done
  if pgrep -f "$binary_pattern" >/dev/null; then
    echo "Anaquel no se cerró en 10 s: se termina el proceso."
    pkill -TERM -f "$binary_pattern" || true
    sleep 2
    pkill -KILL -f "$binary_pattern" 2>/dev/null || true
  fi
fi

rm -rf "$target_app"
ditto "$source_app" "$target_app"
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f "$target_app"
codesign -v "$target_app"
open "$target_app"
echo "Instalado y abierto: $(defaults read "$target_app/Contents/Info" CFBundleShortVersionString)"
