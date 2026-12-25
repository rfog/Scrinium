#!/bin/sh
# Builds LaminaPDF's native library for this machine (macOS or Linux) and leaves it in
# src/Scrinium.Ocr/LaminaPdf/runtimes/<rid>/native. Same commit and patches as tools/Build-LaminaPdf.ps1 (Windows).
# Needs CMake 3.24+, Ninja and a C++20 compiler. On an Intel Mac or Linux x64, NASM too (for the SIMD code of libjpeg-turbo).
set -eu
root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
binding="$root/src/Scrinium.Ocr/LaminaPdf"
commit=$(head -n 1 "$binding/COMMIT" | tr -d '\r')
case "$(uname -s)-$(uname -m)" in
  Darwin-arm64) rid=osx-arm64; lib=liblaminapdf.dylib ;;
  Darwin-x86_64) rid=osx-x64; lib=liblaminapdf.dylib ;;
  Linux-x86_64) rid=linux-x64; lib=liblaminapdf.so ;;
  Linux-aarch64) rid=linux-arm64; lib=liblaminapdf.so ;;
  *) echo "Plataforma no prevista: $(uname -s)-$(uname -m)" >&2; exit 1 ;;
esac
# --x64 on an Apple Silicon Mac: the library for Intel Macs (without SIMD for JPEG, that needs NASM); Rosetta runs its tests
cross=
if [ "${1:-}" = --x64 ] && [ "$rid" = osx-arm64 ]; then
  rid=osx-x64
  cross="-DCMAKE_SYSTEM_NAME=Darwin -DCMAKE_SYSTEM_PROCESSOR=x86_64 -DCMAKE_OSX_ARCHITECTURES=x86_64"
fi
# Without this the library asks for the macOS of the machine that builds it. 15.0 is the app's minimum.
export MACOSX_DEPLOYMENT_TARGET=15.0
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
git clone --quiet https://github.com/SecureCMD/laminapdf "$work/src"
git -C "$work/src" -c advice.detachedHead=false checkout --quiet "$commit"
for patch in "$binding"/*.patch; do git -C "$work/src" apply --ignore-whitespace "$patch"; done
cmake -S "$work/src" -B "$work/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DLAMINA_INSTALL=OFF $cross
# GCC 16 no longer knows the evex512 target that libdeflate 1.24 asks for from GCC 14 on (it is always on there)
features="$work/build/_deps/libdeflate-src/lib/x86/cpu_features.h"
if [ -f "$features" ]; then
  sed 's/&& !defined(__EVEX512__) /\&\& !defined(__EVEX512__) \&\& !(defined(__GNUC__) \&\& !defined(__clang__) \&\& __GNUC__ >= 16) /' "$features" > "$features.new"
  mv "$features.new" "$features"
fi
cmake --build "$work/build"
ctest --test-dir "$work/build" --output-on-failure
mkdir -p "$binding/runtimes/$rid/native"
cp -L "$(find "$work/build" -name "$lib" -not -path '*/_deps/*' | head -n 1)" "$binding/runtimes/$rid/native/$lib"
case "$rid" in
  osx-*) strip -x "$binding/runtimes/$rid/native/$lib" ;;
  linux-*) strip --strip-unneeded "$binding/runtimes/$rid/native/$lib" ;;
esac
ls -l "$binding/runtimes/$rid/native/$lib"
