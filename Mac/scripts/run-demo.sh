#!/bin/sh
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
demo_root="$project_root/DemoBase"
state_root="$project_root/.demo-state"
mkdir -p "$state_root"

if [ ! -f "$state_root/config.json" ]; then
  cat > "$state_root/config.json" <<EOF
{
  "Bases": [
    {
      "Name": "DemoBase",
      "BaseRoot": "$demo_root",
      "PortableId": "ScriniumMac-DemoBase",
      "IncludedFolders": [],
      "Extensions": [],
      "Recursive": true,
      "SkipCloudPlaceholders": true,
      "DownloadOnlineFiles": false,
      "NamesFirst": false
    }
  ],
  "Feeds": [],
  "AiEndpoint": "http://localhost:1234",
  "AiModel": ""
}
EOF
fi

export SCRINIUM_MAC_DATA_DIR="$state_root"
exec dotnet run --project "$project_root/src/Anaquel.Mac/Anaquel.Mac.csproj" -- "$@"
