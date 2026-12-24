#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet publish src/Gearlever.App/Gearlever.App.csproj -c Release -r linux-x64 -o publish
echo "Published to $(pwd)/publish/gearlever"
