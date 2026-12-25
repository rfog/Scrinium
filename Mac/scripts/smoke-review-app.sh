#!/bin/sh
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd -P)
demo_root=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$project_root/.demo-state")
app=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$demo_root/Distribution/AnaquelMacReview.app")
data_directory=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$demo_root/NextReviewData")
info="$app/Contents/Info.plist"
executable="$app/Contents/MacOS/ScriniumMac"

case "$app/" in
  "$demo_root/"*) ;;
  *) echo "La app de revisión debe estar dentro de .demo-state/: $app" >&2; exit 2 ;;
esac
case "$data_directory/" in
  "$demo_root/"*) ;;
  *) echo "El perfil de revisión debe estar dentro de .demo-state/: $data_directory" >&2; exit 2 ;;
esac

[ -f "$info" ] || { echo "No se encontró el Info.plist de revisión." >&2; exit 1; }
[ -x "$executable" ] || { echo "No se encontró el ejecutable de revisión." >&2; exit 1; }
bundle_identifier=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$info")
configured_data=$(/usr/libexec/PlistBuddy -c 'Print :LSEnvironment:SCRINIUM_MAC_DATA_DIR' "$info")
[ "$bundle_identifier" = "com.rfog.ScriniumReview" ] || {
  echo "La identidad del bundle no es la copia de revisión: $bundle_identifier" >&2
  exit 1
}
[ "$configured_data" = "$data_directory" ] || {
  echo "El bundle no apunta al perfil sintético esperado: $configured_data" >&2
  exit 1
}

# Use a private throwaway profile so this smoke test cannot signal or alter the
# review profile if the user has that copy open. LSEnvironment is not inherited
# by direct shell execution, so set the override explicitly.
smoke_data=$(mktemp -d "$demo_root/ReviewSmoke.XXXXXX")
trap 'rm -rf "$smoke_data"' EXIT HUP INT TERM
smoke_data=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$smoke_data")
case "$smoke_data/" in
  "$demo_root/"*) ;;
  *) echo "El perfil temporal salió de .demo-state/: $smoke_data" >&2; exit 2 ;;
esac
SCRINIUM_MAC_DATA_DIR="$smoke_data" "$executable" --quit
today=$(date '+%Y%m%d')
log="$smoke_data/logs/scrinium-$today.log"
grep -Fq 'No había ninguna instancia activa; --quit no requiere iniciar ScriniumMac.' "$log" || {
  echo "El smoke test no confirmó cierre sin instancia ni inicialización de Avalonia." >&2
  exit 1
}
echo "ReviewSmoke=isolated-throwaway-profile; apphost-quit-without-Avalonia; SyntheticOnly=True"
