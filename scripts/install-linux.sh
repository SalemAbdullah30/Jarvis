#!/usr/bin/env bash
# JARVIS home server: install or update on Ubuntu (24.04 or newer), in one go.
#
#   curl -fsSL https://raw.githubusercontent.com/SalemAbdullah30/Jarvis/main/scripts/install-linux.sh | sudo bash
#   (a branch:  ... | sudo bash -s -- BRANCH)        later updates:  jarvis update
#
# What it does, and only adds what's missing:
#   1. Ubuntu packages: .NET 10 SDK, ALSA tools, build tools (from Ubuntu's own repositories)
#   2. a "jarvis" system account (in the audio group) and /opt/jarvis
#   3. the JARVIS code from GitHub, built here
#   4. whisper.cpp's server, built here from its source (v1.9.6), CPU only
#   5. downloads, each checked against a known SHA-256 before it's kept: sherpa-onnx 2.0.3 (Linux library),
#      the Kokoro voice, the Silero voice detector, the "your voice only" model, the Whisper small.en model.
#      These are the same files the Windows JARVIS uses. Nothing else is downloaded.
#   6. the jarvis service (systemd) and the "jarvis" command
# It never downloads an AI model (Ollama) without asking you first, and never changes your settings file once it exists.
set -euo pipefail

# Raised whenever this script gains a step, so an update re-runs itself with the newest copy (see step 3).
INSTALLER_VERSION=6
REPO="https://github.com/SalemAbdullah30/Jarvis"
ROOT=/opt/jarvis
SRC="$ROOT/src"
WHISPER_TAG=v1.9.6
GH=https://github.com/k2-fsa/sherpa-onnx/releases/download
SHERPA_WHEEL_URL=https://files.pythonhosted.org/packages/44/a8/339ae6e5edd700c0e3a5a5dbfa64136d186bf1c1c795295fab0df2b57bf7/sherpa_onnx_core-2.0.3-py3-none-manylinux2014_x86_64.whl
SHERPA_WHEEL_SHA=3c4e54ed9ac03ef8cc9b7340dc18a1203017bdd0e4ecc9923562560006d881e0
KOKORO_SHA=72c347230107ef8a31098ec4d468a605244beef5f1ed00db97efa13518800653
VAD_SHA=9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6
SPEAKER_SHA=e9848563da86f263117134dfd7ad63c92355b37de492b55e325400c9d9c39012
SPEAKER_NEW_SHA=ce2c5db3fb2c438f1d58de35577c951bc27ea0d41ef74968de4a480a1a59e39b

say()  { printf '\n\033[1;36m%s\033[0m\n' "$*"; }
ok()   { printf '  \033[32m✓\033[0m %s\n' "$*"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$*"; }
die()  { printf '\n\033[31mStopped: %s\033[0m\n' "$*" >&2; exit 1; }
# A yes/no question on the terminal, even when this script comes through a pipe. No terminal: the answer is no.
ask()  { local answer=""; if [ -r /dev/tty ]; then read -r -p "  $1 [y/N] " answer < /dev/tty || true; fi; [[ "$answer" =~ ^[Yy] ]]; }

[ "$(id -u)" -eq 0 ] || die "run it with sudo:  curl -fsSL .../install-linux.sh | sudo bash"
[ "$(uname -m)" = x86_64 ] || die "this installer is for 64-bit Intel/AMD servers (found $(uname -m))."
command -v apt-get >/dev/null || die "this installer needs Ubuntu (apt)."

# git in JARVIS's own copy of the code. The exception is given here, on the command line, because older installs left
# that folder owned by the jarvis account and git refuses to work in it as root ("dubious ownership").
gsrc() { git -c safe.directory="$SRC" -C "$SRC" "$@"; }

# Which branch: the one given (… | sudo bash -s -- BRANCH), else the one installed last time, else main.
BRANCH="${1:-${JARVIS_BRANCH:-}}"
if [ -z "$BRANCH" ] && [ -s "$ROOT/branch" ]; then BRANCH=$(cat "$ROOT/branch"); fi
if [ -z "$BRANCH" ] && [ -d "$SRC/.git" ]; then BRANCH=$(gsrc rev-parse --abbrev-ref HEAD 2>/dev/null || true); fi
BRANCH="${BRANCH:-main}"

TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

sha_of() { sha256sum "$1" | cut -d' ' -f1; }
# fetch URL FILE SHA: downloads to FILE only if it matches SHA; an existing matching file is kept.
fetch() {
  local url=$1 file=$2 sha=$3
  if [ -f "$file" ] && [ "$(sha_of "$file")" = "$sha" ]; then return 0; fi
  curl -fL --retry 3 --progress-bar -o "$file.download" "$url" || { rm -f "$file.download"; die "download failed: $url"; }
  if [ "$(sha_of "$file.download")" != "$sha" ]; then rm -f "$file.download"; die "$(basename "$file") failed its checksum. Nothing was kept."; fi
  mv -f "$file.download" "$file"
}

say "1/6  Ubuntu packages"
apt-get update -qq
apt-get install -y -qq git curl ca-certificates alsa-utils build-essential cmake bzip2 unzip python3 playerctl gstreamer1.0-tools gstreamer1.0-plugins-good gstreamer1.0-plugins-ugly >/dev/null
if ! command -v dotnet >/dev/null || ! dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
  apt-get install -y -qq dotnet-sdk-10.0 >/dev/null 2>&1 \
    || die ".NET 10 isn't in this Ubuntu's repositories. JARVIS needs Ubuntu 24.04 or newer (or Microsoft's .NET packages)."
fi
ok "packages ready ($(dotnet --version 2>/dev/null | head -1) .NET SDK)"

say "2/6  The jarvis account and $ROOT"
if ! id jarvis >/dev/null 2>&1; then
  useradd --system --home-dir "$ROOT" --shell /usr/sbin/nologin jarvis
fi
usermod -aG audio jarvis
mkdir -p "$ROOT"/{app,config,data,tools/sherpa,tools/whisper,models/kokoro,models/vad,models/speaker}
ok "account jarvis (audio group), folder $ROOT"

say "3/6  JARVIS from GitHub ($BRANCH) and building it"
if [ -d "$SRC/.git" ]; then
  gsrc fetch -q --depth 1 origin "$BRANCH"
  gsrc checkout -q -f -B "$BRANCH" FETCH_HEAD
else
  rm -rf "$SRC"
  git clone -q --depth 1 --branch "$BRANCH" "$REPO" "$SRC"
fi
chown -R root:root "$SRC"   # the code stays root's; the service never needs to change it
echo "$BRANCH" > "$ROOT/branch"
# "jarvis update" starts the copy of this script that was already here; if GitHub's copy has new steps, continue with it.
NEW_VERSION=$(grep -m1 -oE '^INSTALLER_VERSION=[0-9]+' "$SRC/scripts/install-linux.sh" | cut -d= -f2 || echo 0)
if [ -z "${JARVIS_REEXEC:-}" ] && [ "${NEW_VERSION:-0}" -gt "$INSTALLER_VERSION" ]; then
  ok "a newer installer came with the update; continuing with it"
  JARVIS_REEXEC=1 exec bash "$SRC/scripts/install-linux.sh" "$BRANCH"
fi
ok "code at $(gsrc log -1 --format='%h %s' | cut -c1-70)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
dotnet publish "$SRC/src/Jarvis.Server/Jarvis.Server.csproj" -c Release -o "$TMP/app" --nologo -v quiet >"$TMP/build.log" 2>&1 \
  || { tail -30 "$TMP/build.log"; die "the build failed (log above)."; }
# The version that runs now, its settings and what JARVIS remembers, as deploy.sh keeps them:  sudo bash /opt/jarvis/src/scripts/linux/deploy.sh --undo
SAVED=""
EXT=/usr/share/gnome-shell/extensions/jarvis-desktop@salemabdullah30.github.io
if [ -s "$ROOT/app/jarvis-server.dll" ]; then
  SAVED="$ROOT/backup/$(date +%Y%m%d-%H%M%S)"
  install -d -m 700 -o root -g root "$ROOT/backup" "$SAVED"
  cp -a "$ROOT/app" "$ROOT/config" "$ROOT/data" "$SAVED/"
  [ ! -f /usr/local/bin/jarvis ] || cp -a /usr/local/bin/jarvis "$SAVED/jarvis.sh"
  [ ! -d "$EXT" ] || cp -a "$EXT" "$SAVED/extension"
  ls -1d "$ROOT"/backup/*/ | head -n -3 | xargs -r rm -rf
  ok "the version before is saved in $SAVED"
fi
rm -rf "$ROOT/app" && mv "$TMP/app" "$ROOT/app"
cp "$SRC/config/persona.md" "$SRC/config/server-persona.md" "$SRC/config/kokoro-words.txt" "$ROOT/config/"
install -m 0755 "$SRC/scripts/linux/jarvis" /usr/local/bin/jarvis
ok "built $ROOT/app/jarvis-server and the jarvis command"

say "4/6  whisper.cpp (speech-to-text), built for this CPU"
if [ ! -x "$ROOT/tools/whisper/whisper-server" ] || [ "$(cat "$ROOT/tools/whisper/VERSION" 2>/dev/null)" != "$WHISPER_TAG" ]; then
  git -c advice.detachedHead=false clone -q --depth 1 --branch "$WHISPER_TAG" https://github.com/ggml-org/whisper.cpp "$TMP/whisper" 2>"$TMP/whisper.log" \
    || { cat "$TMP/whisper.log"; die "couldn't get whisper.cpp $WHISPER_TAG from GitHub."; }
  cmake -S "$TMP/whisper" -B "$TMP/whisper/build" -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF \
        -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_EXAMPLES=ON -DWHISPER_BUILD_SERVER=ON >"$TMP/whisper.log" 2>&1 \
    && cmake --build "$TMP/whisper/build" -j "$(nproc)" --target whisper-server >>"$TMP/whisper.log" 2>&1 \
    || { tail -30 "$TMP/whisper.log"; die "whisper.cpp didn't build (log above)."; }
  install -m 0755 "$TMP/whisper/build/bin/whisper-server" "$ROOT/tools/whisper/whisper-server"
  echo "$WHISPER_TAG" > "$ROOT/tools/whisper/VERSION"
fi
ok "whisper-server $WHISPER_TAG"

say "5/6  Voice, voice detector, voice check and speech model (checked downloads)"
# sherpa-onnx's Linux C library (the same version as the Windows DLLs), from its official PyPI package
if [ ! -f "$ROOT/tools/sherpa/libsherpa-onnx-c-api.so" ]; then
  fetch "$SHERPA_WHEEL_URL" "$TMP/sherpa.whl" "$SHERPA_WHEEL_SHA"
  unzip -q -o -j "$TMP/sherpa.whl" 'sherpa_onnx/lib/libsherpa-onnx-c-api.so' 'sherpa_onnx/lib/libonnxruntime.so' -d "$ROOT/tools/sherpa"
fi
ok "sherpa-onnx 2.0.3"
if [ ! -f "$ROOT/models/kokoro/model.int8.onnx" ]; then
  fetch "$GH/tts-models/kokoro-int8-multi-lang-v1_0.tar.bz2" "$TMP/kokoro.tar.bz2" "$KOKORO_SHA"
  tar -xjf "$TMP/kokoro.tar.bz2" -C "$TMP"
  k="$TMP/kokoro-int8-multi-lang-v1_0"
  cp "$k/model.int8.onnx" "$k/voices.bin" "$k/tokens.txt" "$k/lexicon-gb-en.txt" "$k/LICENSE" "$k/README.md" "$ROOT/models/kokoro/"
  # words the British list lacks, from the American list (as on Windows)
  awk 'NR==FNR { gb[$1]=1; next } !($1 in gb)' "$k/lexicon-gb-en.txt" "$k/lexicon-us-en.txt" > "$ROOT/models/kokoro/lexicon-us-extra.txt"
fi
ok "Kokoro voice (bm_fable)"
fetch "$GH/asr-models/silero_vad.onnx" "$ROOT/models/vad/silero_vad.onnx" "$VAD_SHA"
ok "Silero voice detector"
speaker="$ROOT/models/speaker/wespeaker_en_voxceleb_resnet34_LM.onnx"
if ! { [ -f "$speaker" ] && [ "$(sha_of "$speaker")" = "$SPEAKER_SHA" ]; }; then
  curl -fL --retry 3 --progress-bar -o "$speaker.download" "$GH/speaker-recongition-models/wespeaker_en_voxceleb_resnet34_LM.onnx" || die "download failed: voice check model"
  # Since Dec 2026 the same file comes with one setting appended (39 bytes); the first 26,530,550 bytes are the checked file.
  if [ "$(sha_of "$speaker.download")" = "$SPEAKER_NEW_SHA" ]; then truncate -s 26530550 "$speaker.download"; fi
  [ "$(sha_of "$speaker.download")" = "$SPEAKER_SHA" ] || { rm -f "$speaker.download"; die "the voice check model failed its checksum. Nothing was kept."; }
  mv -f "$speaker.download" "$speaker"
fi
ok "voice check model"
whisper_model="$ROOT/models/ggml-small.en.bin"
if [ ! -f "$whisper_model" ]; then
  oid=$(curl -fsSL https://huggingface.co/api/models/ggerganov/whisper.cpp/tree/main \
        | python3 -c 'import json,sys; print(next((f["lfs"]["oid"] for f in json.load(sys.stdin) if f.get("path")=="ggml-small.en.bin" and f.get("lfs")), ""))')
  [ -n "$oid" ] || die "Hugging Face's file list has no checksum for ggml-small.en.bin; not downloading."
  echo "  Whisper small.en (about 466 MB):"
  fetch "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin" "$whisper_model" "$oid"
fi
ok "Whisper small.en"

say "6/6  Settings and the jarvis service"
if [ ! -f "$ROOT/config/server.json" ]; then
  cp "$SRC/scripts/linux/server.json" "$ROOT/config/server.json"
  if command -v tailscale >/dev/null && tailscale ip -4 >/dev/null 2>&1; then
    sed -i 's/"allow_tailscale": false/"allow_tailscale": true/' "$ROOT/config/server.json"
    ok "Tailscale found ($(tailscale ip -4 | head -1)): paired devices may also reach JARVIS through it"
  fi
  ok "settings: $ROOT/config/server.json (new)"
else
  ok "settings: $ROOT/config/server.json (kept as you left it)"
fi
bash "$SRC/scripts/linux/vision-model.sh" && ok "the model that looks through the cameras" || warn "the vision model wasn't installed (see above); everything else is. Again: sudo bash $SRC/scripts/linux/vision-model.sh"
bash "$SRC/scripts/linux/wake-model.sh" && ok "the wake word (Hey Jarvis)" || warn "the wake word models weren't installed (see above); everything else is. Again: sudo bash $SRC/scripts/linux/wake-model.sh"
bash "$SRC/scripts/linux/tv-library.sh" && ok "the TV remote's library" || warn "the TV remote's library wasn't installed (see above); everything else is. Again: sudo bash $SRC/scripts/linux/tv-library.sh"
chown jarvis:jarvis "$ROOT"
chown -R jarvis:jarvis "$ROOT"/{app,config,data,tools,models}
chmod 0700 "$ROOT/data"
install -m 0644 "$SRC/scripts/linux/jarvis.service" /etc/systemd/system/jarvis.service
systemctl daemon-reload
systemctl enable -q jarvis
# The n8n workflows that come with JARVIS, published and registered. They're for this version of him, so before he starts.
if [ -f /opt/n8n/compose.yml ]; then
  bash "$SRC/scripts/linux/n8n/install-workflows.sh" && ok "n8n workflows installed" || warn "the n8n workflows weren't all installed (see above); everything else is. Again: sudo bash $SRC/scripts/linux/n8n/install-workflows.sh"
fi
systemctl restart jarvis
if command -v ufw >/dev/null && ufw status | grep -q '^Status: active'; then
  for net in 10.0.0.0/8 172.16.0.0/12 192.168.0.0/16 100.64.0.0/10; do ufw allow from "$net" to any port 47830 proto tcp comment 'JARVIS (home network only)' >/dev/null; done
  ok "firewall: port 47830 open to the home network and Tailscale only"
fi
up() { for _ in $(seq 20); do curl -fs -m2 http://127.0.0.1:47830/status >/dev/null && return 0; sleep 1; done; return 1; }
if up; then ok "the jarvis service is running and answers"
elif [ -n "$SAVED" ]; then
  journalctl -u jarvis -n 20 --no-pager || true
  systemctl stop jarvis; rm -rf "$ROOT/app"; cp -a "$SAVED/app" "$ROOT/app"
  [ ! -f "$SAVED/jarvis.sh" ] || cp -a "$SAVED/jarvis.sh" /usr/local/bin/jarvis
  systemctl start jarvis
  up && die "the new version didn't start (log above). The one before is back and running." || die "neither version starts. The copy is in $SAVED; see journalctl -u jarvis -n 40"
else warn "the jarvis service didn't start: journalctl -u jarvis -n 40"; fi

# pull_model NAME: asks Ollama (on 127.0.0.1:11434) to download a model, showing progress every 10%.
pull_model() {
  curl -fsSN --max-time 7200 http://127.0.0.1:11434/api/pull -d "{\"model\":\"$1\"}" | python3 -c '
import json, sys
last, ok = -10, False
for line in sys.stdin:
    try: m = json.loads(line)
    except ValueError: continue
    if m.get("error"): print("  " + m["error"]); sys.exit(1)
    total, done = m.get("total") or 0, m.get("completed") or 0
    if total > 100_000_000:
        pct = int(done * 100 / total)
        if pct >= last + 10: print(f"  {pct}% of {total / 1e9:.1f} GB", flush=True); last = pct
    ok = m.get("status") == "success"
sys.exit(0 if ok else 1)'
}

say "The desktop on this machine"
# JARVIS controls the Ubuntu desktop through a small GNOME extension (GNOME lets only its own extensions control
# windows, take screenshots, click and type) and a helper that runs as the person signed in. The helper and the
# service share a key that only they can read (group jarvis).
UUID=jarvis-desktop@salemabdullah30.github.io
DESKTOP_USER="${SUDO_USER:-}"
if [ -z "$DESKTOP_USER" ] || [ "$DESKTOP_USER" = root ]; then
  DESKTOP_USER=$(loginctl list-sessions --no-legend 2>/dev/null | awk '$4=="seat0" && $3!="gdm" {print $3; exit}')
fi
if [ -n "$DESKTOP_USER" ] && id "$DESKTOP_USER" >/dev/null 2>&1 && command -v gnome-shell >/dev/null; then
  if [ ! -s "$ROOT/desktop.key" ]; then head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n' > "$ROOT/desktop.key"; fi
  # Owned by the desktop user (the helper) and readable by group jarvis (the service): nobody else. Not through a new
  # group for the user: that only applies once every session of theirs has ended, and SSH or tmux keep one going.
  chown "$DESKTOP_USER":jarvis "$ROOT/desktop.key"; chmod 0640 "$ROOT/desktop.key"
  rm -rf "/usr/share/gnome-shell/extensions/$UUID"
  cp -r "$SRC/scripts/linux/gnome-extension/$UUID" /usr/share/gnome-shell/extensions/
  chmod -R a+rX "/usr/share/gnome-shell/extensions/$UUID"
  install -m 0644 "$SRC/scripts/linux/jarvis-desktop.service" /etc/systemd/user/jarvis-desktop.service
  install -m 0644 "$SRC/scripts/linux/jarvis-screen.service" /etc/systemd/user/jarvis-screen.service
  uid=$(id -u "$DESKTOP_USER")
  as_user() { sudo -u "$DESKTOP_USER" env XDG_RUNTIME_DIR="/run/user/$uid" DBUS_SESSION_BUS_ADDRESS="unix:path=/run/user/$uid/bus" "$@"; }
  # Turn the extension on for that user (it loads at their next login: GNOME on Wayland can't load new extensions live).
  current=$(as_user gsettings get org.gnome.shell enabled-extensions 2>/dev/null || echo "@as []")
  if ! grep -q "$UUID" <<<"$current"; then
    updated=$(python3 -c 'import ast,sys; c=sys.argv[1].replace("@as ",""); l=ast.literal_eval(c) if c.strip() else []; l.append(sys.argv[2]); print(str(l))' "$current" "$UUID")
    as_user gsettings set org.gnome.shell enabled-extensions "$updated" || warn "couldn't turn the extension on; it can be turned on in the Extensions app"
  fi
  # GNOME's accessibility switch: with it, Firefox and others say what buttons and text they show, so JARVIS can read and click them.
  as_user gsettings set org.gnome.desktop.interface toolkit-accessibility true 2>/dev/null || warn "couldn't turn accessibility on; JARVIS may not see buttons in Firefox"
  as_user systemctl --user daemon-reload 2>/dev/null || true
  as_user systemctl --user enable jarvis-desktop.service jarvis-screen.service >/dev/null 2>&1 || warn "couldn't set the desktop helper to start at login"
  as_user systemctl --user restart jarvis-desktop.service jarvis-screen.service >/dev/null 2>&1 || true
  ok "desktop control for $DESKTOP_USER: GNOME extension and helper installed"
  command -v tesseract >/dev/null || { ask "Install Tesseract (about 5 MB), so JARVIS can read windows that don't describe themselves?" && { apt-get install -y -qq tesseract-ocr >/dev/null || warn "Tesseract didn't install"; }; } || true
  if ! as_user busctl --user call org.gnome.Shell /org/jarvis/Desktop org.jarvis.Desktop Version 2>/dev/null \
       | grep -qF "\\\"version\\\":$(grep -oE '"version": *[0-9]+' "$SRC/scripts/linux/gnome-extension/$UUID/metadata.json" | grep -oE '[0-9]+')"; then
    DESKTOP_RELOGIN=1
  fi
else
  warn "no desktop session found (or no GNOME), so desktop control is skipped; run the installer again from your desktop user with sudo"
fi

say "The AI model"
# The model named in server.json (a small one on a small machine), not a fixed one.
MODEL=$(grep -v '^ *//' "$ROOT/config/server.json" | grep -oE '"name": *"[^"]+"' | head -1 | cut -d'"' -f4)
MODEL="${MODEL:-qwen3:8b}"
if curl -fs --max-time 3 http://127.0.0.1:11434/api/tags -o "$TMP/tags.json"; then
  if grep -qF "\"$MODEL\"" "$TMP/tags.json"; then ok "Ollama has $MODEL"
  else
    warn "Ollama is running but doesn't have $MODEL."
    # Through Ollama's own API, so it works whether Ollama is installed here or runs in Docker.
    if ask "Download $MODEL into Ollama now?"; then
      if pull_model "$MODEL"; then ok "$MODEL ready"; else warn "the download didn't finish; try again: jarvis update"; fi
    else
      echo "  Later:  curl http://127.0.0.1:11434/api/pull -d '{\"model\":\"$MODEL\"}'"
    fi
  fi
else
  warn "Ollama isn't answering on 127.0.0.1:11434. Conversation needs it; waking the PC and passing requests to it don't."
  echo "  If Ollama runs in Docker, publish it on 127.0.0.1:11434. To install it directly: https://ollama.com/download/linux"
fi

if [ "${DESKTOP_RELOGIN:-0}" = 1 ]; then
  say "One more step for desktop control"
  echo "  Log out of Ubuntu and back in once (on the TV), so GNOME loads JARVIS's desktop extension."
  echo "  After that: jarvis status  should say  Desktop: ready."
fi

say "Done. Next:"
cat <<EOF
  jarvis status                      how everything is
  jarvis pair-pc PC-IP CODE          link to JARVIS on your PC (PC: HUD > Voice & mic > Phone > Pair a phone)
  jarvis enroll                      record your voice, so guests and the TV can't give orders
  jarvis pair                        a code for the iPhone app, or for the Windows JARVIS (scripts\\pair-server.ps1)
  sudo nano $ROOT/config/server.json  set pc.mac for "Jarvis, turn on my PC", pick the mic and speaker
  jarvis say "Good evening, sir."    test the speaker
EOF
