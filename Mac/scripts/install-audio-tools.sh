#!/bin/bash
# Installs the optional macOS audio dependencies in Anaquel's local tools folder.
# This script is opt-in: it is never run by the app or by the build.
set -euo pipefail

if [[ "${1:-}" == "--help" || "${1:-}" == "-h" ]]; then
  echo "Uso: $0 [carpeta-herramientas] [modelo-ggml.bin]"
  echo "Predeterminado: SCRINIUM_MAC_DATA_DIR o ~/.Scrinium, subcarpeta tools/"
  echo "Modelo predeterminado: ggml-large-v3-turbo.bin (descarga grande; puedes elegir una variante q5_0)."
  exit 0
fi

case "$(uname -m)" in
  arm64) DEEP_FILTER_ARCH=aarch64 ;;
  x86_64) DEEP_FILTER_ARCH=x86_64 ;;
  *) echo "Arquitectura no admitida: $(uname -m) (solo Apple Silicon o Intel)." >&2; exit 2 ;;
esac

DATA_DIR="${SCRINIUM_MAC_DATA_DIR:-${HOME}/.Scrinium}"
TOOLS_DIR="${1:-${DATA_DIR}/tools}"
MODEL="${2:-ggml-large-v3-turbo.bin}"
DOWNLOAD_STAGING_FILE=""

cleanup_download_staging() {
  if [[ -n "${DOWNLOAD_STAGING_FILE}" ]]; then
    rm -f "${DOWNLOAD_STAGING_FILE}" 2>/dev/null || true
    DOWNLOAD_STAGING_FILE=""
  fi
}

trap cleanup_download_staging EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

if [[ "${MODEL}" != ggml-*.bin || "${MODEL}" == *"/"* || "${MODEL}" == *".."* ]]; then
  echo "Nombre de modelo no válido: usa un nombre ggml-*.bin, sin rutas." >&2
  exit 2
fi

mkdir -p "${TOOLS_DIR}/models"

download_if_missing() {
  local url="$1" target="$2" minimum_bytes="$3" make_executable="${4:-0}"
  if [[ -L "${target}" ]]; then
    echo "El destino es un enlace simbólico; no se modificó: ${target}" >&2
    return 1
  fi
  if [[ -e "${target}" ]]; then
    if [[ -s "${target}" && "$(wc -c < "${target}")" -ge "${minimum_bytes}" ]]; then
      if [[ "${make_executable}" == "1" && ! -x "${target}" ]]; then
        echo "El destino existe, pero no es ejecutable; se conserva sin cambiar permisos: ${target}" >&2
        return 1
      fi
      echo "Ya existe: ${target}"
      return 0
    fi
    echo "El destino ya existe, pero parece incompleto; se conserva sin sobrescribir: ${target}" >&2
    return 1
  fi
  local partial
  partial="$(mktemp "${target}.part.XXXXXX")"
  DOWNLOAD_STAGING_FILE="${partial}"
  echo "Descargando $(basename "${target}")…"
  if ! curl --fail --location --retry 3 --show-error "${url}" --output "${partial}"; then
    cleanup_download_staging
    return 1
  fi
  if [[ "$(wc -c < "${partial}")" -lt "${minimum_bytes}" ]]; then
    cleanup_download_staging
    echo "La descarga de $(basename "${target}") parece incompleta; no se instaló." >&2
    return 1
  fi
  if [[ "${make_executable}" == "1" ]] && ! chmod u+x "${partial}"; then
    cleanup_download_staging
    echo "No se pudieron preparar los permisos del binario descargado." >&2
    return 1
  fi
  if ! ln "${partial}" "${target}"; then
    cleanup_download_staging
    echo "El destino cambió durante la descarga; no se sobrescribió: ${target}" >&2
    return 1
  fi
  cleanup_download_staging
}

download_if_missing \
  "https://github.com/Rikorose/DeepFilterNet/releases/download/v0.5.6/deep-filter-0.5.6-${DEEP_FILTER_ARCH}-apple-darwin" \
  "${TOOLS_DIR}/deep-filter" 10000000 1
download_if_missing \
  "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/${MODEL}" \
  "${TOOLS_DIR}/models/${MODEL}" 20000000

echo
echo "Herramientas guardadas en: ${TOOLS_DIR}"
if command -v ffmpeg >/dev/null 2>&1; then
  echo "ffmpeg: $(command -v ffmpeg)"
else
  echo "Falta ffmpeg. Puedes instalarlo por separado con Homebrew (brew install ffmpeg) o, en un Mac Intel, con MacPorts (sudo port install ffmpeg)."
fi
echo "deep-filter: ${TOOLS_DIR}/deep-filter"
echo "Whisper: ${TOOLS_DIR}/models/${MODEL}"
echo "Selecciona esta carpeta de herramientas en Ajustes → Audio."
