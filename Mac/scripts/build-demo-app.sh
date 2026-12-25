#!/bin/sh
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd -P)
binary="$project_root/src/Anaquel.Mac/bin/Debug/net10.0/ScriniumMac"
app=${ANAQUEL_MAC_DEMO_APP_PATH:-"$project_root/.demo-state/Launcher/ScriniumMac Demo.app"}
app=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$app")
data_directory=${SCRINIUM_MAC_DEMO_DATA_DIR:-"$project_root/.demo-state"}
data_directory=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$data_directory")
data_c_literal=$(python3 -c 'import json,sys; print(json.dumps(sys.argv[1]))' "$data_directory")

case "$app/" in
  "$project_root/.demo-state/"*) ;;
  *) echo "El bundle de demo debe estar bajo .demo-state/: $app" >&2; exit 2 ;;
esac

case "$data_directory/" in
  "$project_root/.demo-state/"*) ;;
  *) echo "El perfil de demo debe estar bajo .demo-state/: $data_directory" >&2; exit 2 ;;
esac

if [ ! -x "$binary" ]; then
  echo "No existe la app compilada: $binary" >&2
  echo "Compila primero la configuración ScriniumMac Demo desde Rider." >&2
  exit 1
fi

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
iconset="$app/Contents/Resources/Anaquel.iconset"
rm -rf "$iconset"
xcrun swift "$project_root/scripts/generate-app-icon.swift" "$iconset"
iconutil -c icns "$iconset" -o "$app/Contents/Resources/Anaquel.icns"
rm -rf "$iconset"
cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>launcher</string>
  <key>CFBundleIdentifier</key><string>com.rfog.ScriniumDemo</string>
  <key>CFBundleName</key><string>ScriniumMac Demo</string>
  <key>CFBundleIconFile</key><string>Anaquel</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppleEventsUsageDescription</key><string>Scrinium usa Apple Events para copiar el texto seleccionado desde la app activa, abrir una ventana nueva del Finder con su atajo global y abrir Terminal cuando instalas herramientas de audio.</string>
  <key>NSMicrophoneUsageDescription</key><string>Anaquel usa el micrófono para grabar notas de audio en el Inbox mientras tienes abierta la ventana «Nota de audio».</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
  <key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/><key>NSAllowsArbitraryLoadsInWebContent</key><true/></dict>
</dict>
</plist>
PLIST
"/usr/libexec/PlistBuddy" \
  -c 'Add :LSEnvironment dict' \
  -c "Add :LSEnvironment:SCRINIUM_MAC_DATA_DIR string $data_directory" \
  "$app/Contents/Info.plist"
printf 'APPL????' > "$app/Contents/PkgInfo"
cat > "$app/Contents/MacOS/launcher.c" <<LAUNCHER_C
#include <libgen.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

#define DEMO_DATA_DIRECTORY $data_c_literal

int main(int argc, char **argv) {
    char executable[PATH_MAX];
    if (!realpath(argv[0], executable)) return 126;
    char *path = executable;
    for (int i = 0; i < 6; i++) path = dirname(path);
    char root[PATH_MAX];
    if (snprintf(root, sizeof(root), "%s", path) >= (int)sizeof(root)) return 126;
    char binary[PATH_MAX];
    if (snprintf(binary, sizeof(binary), "%s/src/Anaquel.Mac/bin/Debug/net10.0/ScriniumMac", root) >= (int)sizeof(binary)) return 126;
    if (setenv("SCRINIUM_MAC_DATA_DIR", DEMO_DATA_DIRECTORY, 1) != 0 || chdir(root) != 0) return 126;
    argv[0] = binary;
    execv(binary, argv);
    perror("ScriniumMac");
    return 127;
}
LAUNCHER_C
clang "$app/Contents/MacOS/launcher.c" -o "$app/Contents/MacOS/launcher"
rm "$app/Contents/MacOS/launcher.c"
chmod +x "$app/Contents/MacOS/launcher"
echo "$app"
