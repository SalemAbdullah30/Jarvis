#!/usr/bin/env bash
# On JARVIS's own server: makes the package for another Ubuntu desktop, dist/jarvis-agent-ubuntu.tar.gz. It holds the program (with .NET inside, so nothing has to be
# installed for it there), JARVIS's GNOME extension, the service, install.sh and this server's Tailscale address. No key: that comes with pairing. sudo ~/jarvis/deploy runs it.
set -euo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd); TO=${1:-$HERE/dist}
P=$(mktemp -d); trap 'rm -rf "$P"' EXIT; D=$P/jarvis-agent; mkdir -p "$D" "$TO"
DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet publish "$HERE/src/Jarvis.Server/Jarvis.Server.csproj" -c Release -r linux-x64 --self-contained -p:DebugType=none -o "$D/app" -v quiet -nologo --disable-build-servers --artifacts-path "$P/build"
cp -r "$HERE/scripts/linux/gnome-extension/jarvis-desktop@salemabdullah30.github.io" "$D/"
cp "$HERE"/scripts/linux/agent/{install.sh,jarvis-agent.service} "$D/"
sed 's#/opt/jarvis/app#%h/.local/share/jarvis-agent/app#' "$HERE/scripts/linux/jarvis-screen.service" > "$D/jarvis-screen.service"
tailscale ip -4 | head -1 > "$D/server.txt"
tar -C "$P" -czf "$TO/jarvis-agent-ubuntu.tar.gz.new" jarvis-agent; mv "$TO/jarvis-agent-ubuntu.tar.gz.new" "$TO/jarvis-agent-ubuntu.tar.gz"
