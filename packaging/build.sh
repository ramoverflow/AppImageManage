#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet publish src/AppImageManage.App/AppImageManage.App.csproj -c Release -r linux-x64 -o publish
echo "Published to $(pwd)/publish/AppImageManage"
