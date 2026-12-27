#!/bin/bash
# Builds the Windows agent here and packs it with its installer: FOLDER/jarvis-agent-windows.zip (default dist/; not in Git: it names this server). sudo ~/jarvis/deploy runs it.
set -Eeuo pipefail
cd "$(dirname "$0")/../.."; TO=${1:-dist}
P=$(mktemp -d); trap 'rm -rf "$P"' EXIT
DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet publish src/Jarvis.Agent -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -v quiet -nologo --disable-build-servers --artifacts-path "$P/build" -o "$P/out"
mkdir -p "$P/zip" "$TO"; cp "$P/out/JarvisAgent.exe" scripts/windows-agent/*.ps1 scripts/windows-agent/*.cmd "$P/zip/"
sed -i 's/\r$//; s/$/\r/' "$P/zip/"*.ps1 "$P/zip/"*.cmd
(cd "$P/zip"; sha256sum JarvisAgent.exe | cut -d' ' -f1 > JarvisAgent.exe.sha256)
tailscale status --json | python3 -c 'import json,sys; print(json.load(sys.stdin)["Self"]["DNSName"].rstrip("."))' > "$P/zip/server.txt"
python3 -I - "$P/zip" "$TO/jarvis-agent-windows.zip.new" <<'P'
import os, sys, zipfile
with zipfile.ZipFile(sys.argv[2], 'w', zipfile.ZIP_DEFLATED) as z:
    for f in sorted(os.listdir(sys.argv[1])): z.write(os.path.join(sys.argv[1], f), f)
P
mv "$TO/jarvis-agent-windows.zip.new" "$TO/jarvis-agent-windows.zip"
