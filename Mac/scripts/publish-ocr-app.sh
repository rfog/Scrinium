#!/bin/sh
# The OCR application (src/Scrinium.Ocr.App) as a Mac bundle in dist/, for this CPU or, with --x64, for Intel. Its name and version come from AppName.props.
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd -P)
source="$project_root/../src/Scrinium.Ocr.App"
rid=osx-arm64
arch_name=arm64
if [ "$(uname -m)" = x86_64 ] || [ "${1:-}" = --x64 ]; then rid=osx-x64; arch_name=x86_64; fi
name=$(sed -n 's:.*<OcrAppName>\(.*\)</OcrAppName>.*:\1:p' "$source/AppName.props")
version=$(sed -n 's:.*<OcrAppVersion>\(.*\)</OcrAppVersion>.*:\1:p' "$source/AppName.props")
case "$name" in ""|*[!A-Za-z0-9]*) echo "El nombre de AppName.props solo puede llevar letras sin acento y cifras: $name" >&2; exit 2 ;; esac
bundle_identifier="com.rfog.$name"
sign_identity=${ANAQUEL_SIGN_IDENTITY:--}
app="$project_root/dist/$name.app"
contents="$app/Contents"
macos="$contents/MacOS"
export DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER=1
export MSBUILDDISABLENODEREUSE=1

rm -rf "$app"
mkdir -p "$macos" "$contents/Resources"

iconset="$contents/Resources/app.iconset"
mkdir "$iconset"
for size in 16 32 128 256 512; do
  sips -z $size $size "$source/Assets/app-1024.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  sips -z $((size * 2)) $((size * 2)) "$source/Assets/app-1024.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$contents/Resources/app.icns"
rm -rf "$iconset"

dotnet publish "$source/Scrinium.Ocr.App.csproj" --framework net10.0 --configuration Release --runtime "$rid" --self-contained true \
  --verbosity minimal -p:NuGetAudit=false -p:PublishSingleFile=false -p:UseAppHost=true -m:1 -nr:false -o "$macos"
test -f "$macos/MacVisionOcr.swift"
test -f "$macos/MacSpelling.swift"
for binary in "$macos/$name" "$macos"/*.dylib; do
  if ! lipo -archs "$binary" | tr ' ' '\n' | grep -qx "$arch_name"; then echo "$(basename "$binary") no es para $arch_name" >&2; exit 1; fi
done

python3 - "$contents/Info.plist" "$name" "$bundle_identifier" "$version" <<'PY'
import plistlib
import sys

path, name, bundle_identifier, version = sys.argv[1:]
with open(path, "wb") as target:
    plistlib.dump({
        "CFBundleExecutable": name, "CFBundleIdentifier": bundle_identifier, "CFBundleName": name, "CFBundleIconFile": "app",
        "CFBundlePackageType": "APPL", "CFBundleShortVersionString": version, "CFBundleVersion": version,
        # The open and save panels of the system, in Spanish like the rest
        "CFBundleDevelopmentRegion": "es", "CFBundleLocalizations": ["es"],
        "LSMinimumSystemVersion": "15.0", "NSHighResolutionCapable": True,
        # «Abrir con», and dropping on the Dock; never the program a PDF opens with by default
        "CFBundleDocumentTypes": [{"CFBundleTypeName": "PDF e imágenes", "CFBundleTypeRole": "Viewer", "LSHandlerRank": "Alternate",
                                   "LSItemContentTypes": ["com.adobe.pdf", "public.image", "public.folder"]}],
    }, target, sort_keys=True)
PY
printf 'APPL????' > "$contents/PkgInfo"
chmod +x "$macos/$name"
plutil -lint "$contents/Info.plist"
/usr/bin/codesign --force --deep --sign "$sign_identity" "$app"
/usr/bin/codesign --verify --deep --strict "$app"
echo "$name $version ($arch_name): $app"
