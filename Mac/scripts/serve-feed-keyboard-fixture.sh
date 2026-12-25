#!/bin/sh
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
fixture_directory="$project_root/.demo-state/FeedKeyboardFixture"

if [ ! -f "$fixture_directory/feed.xml" ] || [ ! -f "$fixture_directory/empty.xml" ]; then
  echo "No se encuentra el fixture sintético: $fixture_directory" >&2
  exit 2
fi

echo "Fixtures sintéticos disponibles solo en http://127.0.0.1:18765/feed.xml, /empty.xml y /capture.html"
echo "Pulsa Ctrl+C para detener el servidor."
exec python3 -m http.server 18765 --bind 127.0.0.1 --directory "$fixture_directory"
