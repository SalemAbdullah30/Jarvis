#!/usr/bin/env bash
# On JARVIS's own server: makes the package for another Ubuntu desktop. It installs nothing and contacts nothing.   bash scripts/linux/agent/package.sh FOLDER
# In it: the program (with .NET inside, so nothing else has to be installed there), JARVIS's GNOME extension, the service, install.sh, and a new secret key
# for that one machine. Whoever has the key and an account there can move its windows: carry the package over by scp, and delete it afterwards.
set -euo pipefail
umask 077
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd); TO=${1:?Give an empty folder for the package.}
mkdir -p "$TO"; [ -z "$(ls -A "$TO")" ] || { echo "$TO isn't empty." >&2; exit 1; }
DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet publish "$HERE/src/Jarvis.Server/Jarvis.Server.csproj" -c Release -r linux-x64 --self-contained -o "$TO/app" -v quiet -nologo --disable-build-servers
cp -r "$HERE/scripts/linux/gnome-extension/jarvis-desktop@salemabdullah30.github.io" "$TO/"
cp "$HERE"/scripts/linux/agent/{install.sh,jarvis-agent.service} "$TO/"
head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n' > "$TO/desktop.key"
echo "The package is in $TO."
