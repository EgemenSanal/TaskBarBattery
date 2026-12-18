#!/bin/zsh
# Builds dist/TaskBarBattery.exe (Windows 11 x64, self-contained single file) from macOS.
set -euo pipefail
cd "$(dirname "$0")"
rm -rf dist
dotnet publish src/TaskBarBattery/TaskBarBattery.csproj -c Release -r win-x64 --self-contained true -o dist
ls -lh dist
