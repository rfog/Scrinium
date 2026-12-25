#!/bin/sh
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
# --release: the app to install in /Applications. It keeps the normal profile (~/.Scrinium), instead of a profile under .demo-state, and
# goes to dist/. Without it, a demo or review copy with its own synthetic profile, as always.
# --x64: for Intel Macs (osx-x64). A separate bundle, not a universal one: dist/Scrinium_x86.app, or ScriniumMac_x86.app for a demo copy.
release=false
rid=osx-arm64
arch_name=arm64
whisper_arch=macos-arm64
app_suffix=""
while [ $# -gt 0 ]; do
  case "$1" in
    --release) release=true; shift ;;
    --x64) rid=osx-x64; arch_name=x86_64; whisper_arch=macos-x64; app_suffix=_x86; shift ;;
    *) break ;;
  esac
done
if $release; then
  app=${1:-"$project_root/dist/Scrinium$app_suffix.app"}
  bundle_identifier=com.rfog.Scrinium
  data_directory=""
else
  app=${1:-"$project_root/.demo-state/Distribution/ScriniumMac$app_suffix.app"}
  bundle_identifier=${2:-com.rfog.Scrinium}
  data_directory=${3:-"$project_root/.demo-state"}
fi
# Signing identity: a certificate of the keychain (keeps the permissions of macOS between versions) or "-" for ad hoc
sign_identity=${ANAQUEL_SIGN_IDENTITY:--}
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$project_root/Directory.Build.props" | head -n 1)
app=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$app")
demo_root=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$project_root/.demo-state")
dist_root=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$project_root/dist")
contents="$app/Contents"
macos="$contents/MacOS"
export DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER=1
export MSBUILDDISABLENODEREUSE=1

if $release; then
  case "$app" in
    "$dist_root/"*.app) ;;
    *) echo "Por seguridad, la app de --release se genera bajo dist/: $app" >&2; exit 2 ;;
  esac
else
  data_directory=$(python3 -c 'import os,sys; print(os.path.realpath(sys.argv[1]))' "$data_directory")
  case "$app" in
    "$demo_root/"*) ;;
    *) echo "Por seguridad, el destino debe estar bajo .demo-state/: $app" >&2; exit 2 ;;
  esac
  case "$data_directory" in
    "$demo_root"|"$demo_root/"*) ;;
    *) echo "Por seguridad, el perfil debe estar bajo .demo-state/: $data_directory" >&2; exit 2 ;;
  esac
fi
case "$bundle_identifier" in
  ""|.*|*.|*..*|*[!A-Za-z0-9.-]*) echo "Identificador de bundle no válido: $bundle_identifier" >&2; exit 2 ;;
esac

if [ -n "$data_directory" ]; then
  mkdir -p "$data_directory"
  chmod 700 "$data_directory"
fi
# A clean bundle: files of an earlier publication must not stay inside
rm -rf "$app"
mkdir -p "$macos" "$contents/Resources"
iconset="$contents/Resources/Anaquel.iconset"
rm -rf "$iconset"
xcrun swift "$project_root/scripts/generate-app-icon.swift" "$iconset"
iconutil -c icns "$iconset" -o "$contents/Resources/Anaquel.icns"
rm -rf "$iconset"
dotnet restore "$project_root/src/Anaquel.Mac/Anaquel.Mac.csproj" \
  --runtime "$rid" \
  --verbosity minimal \
  --ignore-failed-sources \
  -p:NuGetAudit=false \
  -m:1 \
  -nr:false
for project in \
  "$project_root/../src/Scrinium.Ocr/Scrinium.Ocr.csproj" \
  "$project_root/src/Scrinium.Ocr.Mac/Scrinium.Ocr.Mac.csproj" \
  "$project_root/../src/Scrinium.Search/Scrinium.Search.csproj" \
  "$project_root/../src/Scrinium.Ai/Scrinium.Ai.csproj" \
  "$project_root/../src/Scrinium.Feeds/Scrinium.Feeds.csproj" \
  "$project_root/../src/Scrinium.Audio/Scrinium.Audio.csproj" \
  "$project_root/../src/Scrinium.Remote/Scrinium.Remote.csproj" \
  "$project_root/../src/Scrinium.Core/Scrinium.Core.csproj"
do
  dotnet build "$project" \
    --no-restore \
    --configuration Release \
    --verbosity minimal \
    -m:1 \
    -nr:false
done
dotnet publish "$project_root/src/Anaquel.Mac/Anaquel.Mac.csproj" \
  --no-restore \
  --configuration Release \
  --runtime "$rid" \
  --self-contained true \
  --verbosity minimal \
  -m:1 \
  -nr:false \
  -p:BuildProjectReferences=false \
  -p:BuildInParallel=false \
  -p:PublishSingleFile=false \
  -p:UseSharedCompilation=false \
  -p:UseAppHost=true \
  -o "$macos"

python3 "$project_root/scripts/write-third-party-notices.py" \
  "$macos/ScriniumMac.deps.json" \
  "$project_root/src/Anaquel.Mac/obj/project.assets.json" \
  "$contents/Resources/ThirdPartyNotices.md"

# Whisper's NuGet packages place native runtimes for every OS and CPU under
# runtimes/, regardless of the publish RID. Each bundle is for one CPU; ship only
# its standard and CoreML macOS engines (Metal exists only on arm64).
runtime_assets="$macos/runtimes"
if [ ! -d "$runtime_assets" ]; then
  echo "No se encontraron motores nativos de Whisper en la publicación $arch_name." >&2
  exit 1
fi
for candidate in "$runtime_assets"/*; do
  [ -d "$candidate" ] || continue
  case "$(basename "$candidate")" in
    "$whisper_arch"|coreml|"$rid") ;;
    *) rm -rf "$candidate" ;;
  esac
done
if [ -d "$runtime_assets/coreml" ]; then
  for candidate in "$runtime_assets/coreml"/*; do
    [ -d "$candidate" ] || continue
    case "$(basename "$candidate")" in
      "$whisper_arch") ;;
      *) rm -rf "$candidate" ;;
    esac
  done
fi
test -f "$runtime_assets/$whisper_arch/libwhisper.dylib"
if [ "$arch_name" = arm64 ]; then test -f "$runtime_assets/$whisper_arch/libggml-metal-whisper.dylib"; fi
test -f "$runtime_assets/coreml/$whisper_arch/libwhisper.coreml.dylib"
# Every native piece must be for this CPU: a stray one from the other publication would not load
for binary in "$macos/ScriniumMac" "$macos"/AnaquelMac* "$macos"/*.dylib "$runtime_assets"/*/*.dylib "$runtime_assets"/*/native/*.dylib "$runtime_assets"/coreml/*/*.dylib; do
  [ -f "$binary" ] || continue
  case "$binary" in *.swift) continue ;; esac
  if ! lipo -archs "$binary" 2>/dev/null | tr ' ' '\n' | grep -qx "$arch_name"; then
    echo "$(basename "$binary") no es para $arch_name: $(lipo -archs "$binary" 2>/dev/null)" >&2
    exit 1
  fi
done

cat > "$contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>ScriniumMac</string>
  <key>CFBundleIdentifier</key><string>com.rfog.Scrinium</string>
  <key>CFBundleName</key><string>Scrinium</string>
  <key>CFBundleIconFile</key><string>Anaquel</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>1.0</string>
  <key>CFBundleDevelopmentRegion</key><string>es</string>
  <key>CFBundleLocalizations</key><array><string>es</string></array>
  <key>NSAppleEventsUsageDescription</key><string>Scrinium usa Apple Events para copiar el texto seleccionado desde la app activa, abrir una ventana nueva del Finder con su atajo global y abrir Terminal cuando instalas herramientas de audio.</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
</dict>
</plist>
PLIST

# Finder and Launch Services use PkgInfo as the bundle type/creator fallback
# when registering an unsigned app bundle.
printf 'APPL????' > "$contents/PkgInfo"

/usr/libexec/PlistBuddy \
  -c 'Add :NSHighResolutionCapable bool true' \
  "$contents/Info.plist"

python3 - "$contents/Info.plist" "$bundle_identifier" "$data_directory" "$version" <<'PY'
import plistlib
import sys

path, bundle_identifier, data_directory, version = sys.argv[1:]
with open(path, "rb") as source:
    info = plistlib.load(source)
info["CFBundleIdentifier"] = bundle_identifier
info["CFBundleShortVersionString"] = version
info["CFBundleVersion"] = version
# The demo and review copies keep their synthetic profile; the installed app uses the normal one (~/.Scrinium)
if data_directory:
    info["LSEnvironment"] = {"SCRINIUM_MAC_DATA_DIR": data_directory}
# The PDF viewer (pdf.js) is served from 127.0.0.1 inside the app; App Transport Security blocks plain http in a bundle unless local loads are allowed
# Feed articles show images from http: sites too (only inside the web views, not for the app's own requests)
info["NSAppTransportSecurity"] = {"NSAllowsLocalNetworking": True, "NSAllowsArbitraryLoadsInWebContent": True}
info["NSMicrophoneUsageDescription"] = "Anaquel usa el micrófono para grabar notas de audio en el Inbox mientras tienes abierta la ventana «Nota de audio»."
# Only the normal app takes scrinium://doc/<uuid> links; review or demo copies must not take them over
if bundle_identifier == "com.rfog.Scrinium":
    info["CFBundleURLTypes"] = [{"CFBundleURLName": "com.rfog.Scrinium.doclink", "CFBundleURLSchemes": ["scrinium"]}]
with open(path, "wb") as target:
    plistlib.dump(info, target, fmt=plistlib.FMT_XML, sort_keys=True)
PY

chmod +x "$macos/ScriniumMac"
plutil -lint "$contents/Info.plist"
file "$macos/ScriniumMac"
# UserNotifications refuses an unsigned macOS app. Ad-hoc signing lets a local
# build request notification permission without a Developer ID certificate.
/usr/bin/codesign --force --deep --sign "$sign_identity" "$app"
/usr/bin/codesign --verify --deep --strict "$app"
if [ "$sign_identity" = "-" ]; then signature="firma ad hoc local"; else signature="firmada con «$sign_identity»"; fi
echo "Aplicación $arch_name autocontenida (macOS 15 o posterior), $signature (sin Developer ID ni notarización): $app"
if [ -n "$data_directory" ]; then
  echo "Identificador: $bundle_identifier; perfil aislado: $data_directory"
else
  echo "Identificador: $bundle_identifier; versión $version; perfil normal (~/.Scrinium)"
fi
