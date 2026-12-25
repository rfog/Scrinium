#!/bin/sh
set -eu

script_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
app=$("$script_dir/build-demo-app.sh")
if /usr/bin/open "$app"; then
  exit 0
fi

echo "Launch Services no ha abierto la demo; se ejecuta el lanzador de la app directamente con el perfil sintético." >&2
exec "$app/Contents/MacOS/launcher" "$@"
