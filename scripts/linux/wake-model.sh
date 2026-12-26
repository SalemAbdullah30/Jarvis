#!/usr/bin/env bash
# openWakeWord's three small models (3.6 MB) for "Hey Jarvis", in /opt/jarvis/models/wake: https://github.com/dscripka/openWakeWord, release v0.5.1.
# The trained models are for non-commercial use (CC BY-NC-SA 4.0). Run by deploy.sh and install-linux.sh, as root. Does nothing when they're there.
set -euo pipefail
TO=${1:-/opt/jarvis/models/wake}; FROM=https://github.com/dscripka/openWakeWord/releases/download/v0.5.1
SUMS="ba2b0e0f8b7b875369a2c89cb13360ff53bac436f2895cced9f479fa65eb176f  melspectrogram.onnx
70d164290c1d095d1d4ee149bc5e00543250a7316b59f31d056cff7bd3075c1f  embedding_model.onnx
94a13cfe60075b132f6a472e7e462e8123ee70861bc3fb58434a73712ee0d2cb  hey_jarvis_v0.1.onnx"
{ [ -d "$TO" ] && cd "$TO" && sha256sum -c --quiet <<< "$SUMS"; } >/dev/null 2>&1 && exit 0
echo "Getting the wake word models (openWakeWord, 3.6 MB)…"
new=$(mktemp -d); trap 'rm -rf "$new"' EXIT
for f in $(awk '{print $2}' <<< "$SUMS"); do curl -fsSL --retry 3 -o "$new/$f" "$FROM/$f"; done
(cd "$new" && sha256sum -c --quiet <<< "$SUMS") || { echo "The downloaded wake word models aren't the expected ones; nothing was installed." >&2; exit 1; }
install -d "$TO"; install -m 0644 "$new"/*.onnx "$TO/"
[ "$(id -u)" != 0 ] || chown -R jarvis:jarvis "$TO"
