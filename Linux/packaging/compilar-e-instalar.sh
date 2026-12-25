#!/usr/bin/env bash
# Builds Scrinium for Linux from this working tree, runs the tests, makes the Arch package and installs it.
# Stops at the first step that fails, so nothing half-built is installed.
set -Eeuo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../.." && pwd)
tests=1
install=1

usage() {
    cat <<'EOF'
Uso: compilar-e-instalar.sh [--sin-pruebas] [--sin-instalar]

Compila el núcleo y la interfaz desde esta copia del repositorio, pasa las pruebas,
genera el paquete de Arch y lo instala con pacman (pide la contraseña de sudo).

  --sin-pruebas    no pasa «dotnet test» (más rápido; solo si acabas de pasarlas)
  --sin-instalar   genera el paquete y se detiene antes de instalarlo
EOF
}

for arg in "$@"; do
    case "$arg" in
        --sin-pruebas) tests=0 ;;
        --sin-instalar) install=0 ;;
        -h|--help|--ayuda) usage; exit 0 ;;
        *) echo "Opción desconocida: $arg" >&2; usage >&2; exit 2 ;;
    esac
done

step() { printf '\n\033[1m==> %s\033[0m\n' "$*"; }
fail() { printf '\n\033[1;31m✗ %s\033[0m\n' "$*" >&2; exit 1; }
trap 'printf "\n\033[1;31m✗ Falló: %s (línea %s). No se ha instalado nada nuevo.\033[0m\n" "$BASH_COMMAND" "$LINENO" >&2' ERR

step "Comprobando las herramientas"
for tool in git dotnet cmake ninja makepkg pacman; do
    command -v "$tool" >/dev/null || fail "Falta «$tool»."
done
dotnet --list-sdks | grep -q '^10\.' || fail "Falta el SDK de .NET 10 (sudo pacman -Syu dotnet-sdk-10.0)."

cd "$root"
echo "Repositorio: $root"
echo "Commit:      $(git log -1 --format='%h %s' | cut -c1-90)"
if [ -n "$(git status --porcelain)" ]; then
    echo "Aviso: hay cambios sin commit; se compilan tal como están."
fi

if [ "$tests" = 1 ]; then
    step "Pasando las pruebas"
    # Isolated data, so no test ever touches the real settings, indexes or Inbox
    scratch=$(mktemp -d)
    trap 'rm -rf "$scratch"' EXIT
    SCRINIUM_DATA="$scratch/data" SCRINIUM_INBOX="$scratch/inbox" dotnet test tests/Scrinium.Tests --nologo
fi

step "Compilando y generando el paquete"
cd "$here"
makepkg -f --noconfirm
package=$(makepkg --packagelist | head -1)
[ -f "$package" ] || fail "makepkg terminó pero no está el paquete: $package"
echo "Paquete: $package"

if [ "$install" = 0 ]; then
    step "Listo (sin instalar)"
    echo "Para instalarlo: sudo pacman -U $package"
    exit 0
fi

step "Instalando (pide la contraseña de sudo)"
sudo pacman -U "$package"

# The capture shortcuts call the copy of the core in ~/.local; keep it the same build as the package
copy="$HOME/.local/share/Scrinium/app"
if [ -f "$copy/scrinium-core.dll" ]; then
    step "Actualizando la copia del núcleo de los atajos ($copy)"
    rm -rf -- "${copy:?}.nuevo"
    cp -a /usr/lib/scrinium "$copy.nuevo"
    rm -rf -- "${copy:?}"
    mv -- "$copy.nuevo" "$copy"
fi

if systemctl --user is-active --quiet scrinium-monitor.service; then
    step "Reiniciando el monitor del Inbox"
    systemctl --user restart scrinium-monitor.service
fi

step "Instalado: $(pacman -Q scrinium)"
if pgrep -x scrinium >/dev/null; then
    echo "Scrinium está abierto con la versión anterior: ciérralo con Salir (o Ctrl+Q) y vuelve a abrirlo."
fi
