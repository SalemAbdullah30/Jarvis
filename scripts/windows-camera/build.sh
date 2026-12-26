#!/bin/bash
# Builds the Windows camera client here and packs it with its installer: dist/jarvis-camera-windows.zip (not in Git: it names this server).
set -Eeuo pipefail
cd "$(dirname "$0")/../.."
P=$(mktemp -d); trap 'rm -rf "$P"' EXIT
dotnet publish src/Jarvis.Camera -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -v quiet -nologo -o "$P/out"
mkdir "$P/zip"; cp "$P/out/JarvisCamera.exe" scripts/windows-camera/*.ps1 scripts/windows-camera/*.cmd "$P/zip/"
sed -i 's/\r$//; s/$/\r/' "$P/zip/"*.ps1 "$P/zip/"*.cmd
(cd "$P/zip"; sha256sum JarvisCamera.exe | cut -d' ' -f1 > JarvisCamera.exe.sha256)
! command -v tailscale >/dev/null || tailscale status --json | python3 -c 'import json,sys; print(json.load(sys.stdin)["Self"]["DNSName"].rstrip("."))' > "$P/zip/server.txt"
mkdir -p dist; rm -f dist/jarvis-camera-windows.zip
python3 -I - "$P/zip" dist/jarvis-camera-windows.zip <<'P'
import os, sys, zipfile
with zipfile.ZipFile(sys.argv[2], 'w', zipfile.ZIP_DEFLATED) as z:
    for f in sorted(os.listdir(sys.argv[1])): z.write(os.path.join(sys.argv[1], f), f)
P
ls -lh dist/jarvis-camera-windows.zip
