#!/usr/bin/env bash
# JARVIS on a server of its own, with a small model: Ollama, light settings, the normal installer, then this checkout.
#   sudo bash ~/jarvis/scripts/linux/setup-standalone.sh
# Safe to run again. Settings that already exist (/opt/jarvis/config/server.json) are kept.
# Stronger hardware later: change model.name in server.json, pull that model, and run: jarvis restart
set -euo pipefail

MODEL=${JARVIS_MODEL:-qwen3:1.7b}
OLLAMA_VERSION=v0.40.25
OLLAMA_SHA=48dae470e2cf4a5d42d36dcf8a9364facef4bd277bf2a7a5e7518a9991d4ef99
CODE=$(cd "$(dirname "$0")/../.." && pwd)
ROOT=/opt/jarvis
die() { printf '\nStopped: %s\n' "$*" >&2; exit 1; }
say() { printf '\n\033[1;36m%s\033[0m\n' "$*"; }

[ "$(id -u)" -eq 0 ] || die "run it with sudo."
[ -n "${SUDO_USER:-}" ] && [ "$SUDO_USER" != root ] || die "run it with sudo from your own account, not as root."
[[ "$MODEL" =~ ^[A-Za-z0-9._:/-]+$ ]] || die "\"$MODEL\" isn't a model name."
# On the disk: Ubuntu keeps /tmp in memory, and these files are big for a small machine (the installer uses it too).
export TMPDIR=/var/tmp
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

say "A  Ollama"
if ! curl -fs --max-time 3 http://127.0.0.1:11434/api/version >/dev/null; then
  if ! command -v ollama >/dev/null; then
    apt-get update -qq && apt-get install -y -qq curl zstd >/dev/null
    archive=${OLLAMA_ARCHIVE:-$WORK/ollama.tar.zst}
    [ -f "$archive" ] || curl -fL --retry 3 --progress-bar -o "$archive" "https://github.com/ollama/ollama/releases/download/$OLLAMA_VERSION/ollama-linux-amd64.tar.zst"
    cp "$archive" "$WORK/checked.tar.zst" 2>/dev/null || die "can't read $archive"
    echo "$OLLAMA_SHA  $WORK/checked.tar.zst" | sha256sum -c --quiet || die "Ollama failed its checksum. Nothing was installed."
    tar --zstd --no-same-owner -xf "$WORK/checked.tar.zst" -C /usr/local
  fi
  id ollama >/dev/null 2>&1 || useradd --system --create-home --home-dir /usr/share/ollama --shell /usr/sbin/nologin ollama
  for g in video render; do if getent group "$g" >/dev/null; then usermod -aG "$g" ollama; fi; done
  install -m 0644 "$CODE/scripts/linux/ollama.service" /etc/systemd/system/ollama.service
  systemctl daemon-reload
  systemctl enable -q ollama
  systemctl restart ollama
  for _ in $(seq 1 30); do curl -fs --max-time 2 http://127.0.0.1:11434/api/version >/dev/null && break; sleep 1; done
fi
curl -fs --max-time 3 http://127.0.0.1:11434/api/version >/dev/null || die "Ollama didn't start: journalctl -u ollama -n 40"
curl -fsSN http://127.0.0.1:11434/api/tags | grep -qF "\"$MODEL\"" || ollama pull "$MODEL"

say "B  Light settings"
if [ ! -f "$ROOT/config/server.json" ]; then
  mkdir -p "$ROOT/config"
  # The room mic starts off (no speech-to-text process) until a microphone is connected; the TV speaks when there is one.
  speaker=default
  if [ -e /proc/asound/NVidia ]; then speaker="plughw:CARD=NVidia,DEV=3"; fi
  tailscale=false
  if command -v tailscale >/dev/null && tailscale ip -4 >/dev/null 2>&1; then tailscale=true; fi
  sed -e "s|\"name\": \"qwen3:8b\"|\"name\": \"$MODEL\"|" \
      -e 's|"keep_warm_minutes": 60|"keep_warm_minutes": 10|' \
      -e 's|"context_tokens": 8192|"context_tokens": 4096|' \
      -e 's|"mode": "addressed"|"mode": "off"|' \
      -e "s|\"speaker\": \"default\"|\"speaker\": \"$speaker\"|" \
      -e "s|\"allow_tailscale\": false|\"allow_tailscale\": $tailscale|" \
      "$CODE/scripts/linux/server.json" > "$ROOT/config/server.json"
fi

say "C  JARVIS (the normal installer)"
bash "$CODE/scripts/install-linux.sh" linux-server

say "D  This checkout's version of JARVIS ($CODE)"
# Built as you, not as root; only the result is copied into place.
mkdir "$WORK/app" && chown "$SUDO_USER" "$WORK" "$WORK/app"
sudo -H -u "$SUDO_USER" env DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 \
  dotnet publish "$CODE/src/Jarvis.Server/Jarvis.Server.csproj" -c Release -o "$WORK/app" --nologo -v quiet
systemctl stop jarvis
rm -rf "$ROOT/app" && cp -r "$WORK/app" "$ROOT/app"
chown -R jarvis:jarvis "$ROOT/app"
systemctl start jarvis
uid=$(id -u "$SUDO_USER")
sudo -u "$SUDO_USER" env XDG_RUNTIME_DIR="/run/user/$uid" systemctl --user restart jarvis-desktop.service 2>/dev/null || true
for _ in $(seq 1 20); do curl -fs --max-time 5 http://127.0.0.1:47830/status >/dev/null && break; sleep 1; done
curl -fs --max-time 5 http://127.0.0.1:47830/status >/dev/null || die "JARVIS didn't start: journalctl -u jarvis -n 50"

say "JARVIS is running and starts by itself after a reboot. Dashboard: http://127.0.0.1:47830/"
echo "Restart the computer once so desktop control loads."
