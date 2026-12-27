#!/usr/bin/env bash
# JARVIS's agent for this Ubuntu desktop: JARVIS on Server 2 can then work on it like on his own. Run it without sudo, in a terminal on this desktop:
#   bash install.sh             installs or updates, and pairs with the code JARVIS gives
#   bash install.sh --pair      only pairs again            bash install.sh --remove    takes all of it away
# Everything goes into this account's own folders: ~/.local/share/jarvis-agent, JARVIS's GNOME extension and two user services (the agent, and the screen for when no monitor is connected). No root, no open port, no firewall rule,
# no new account. Docker, containers, websites, databases and other projects aren't touched. The agent calls JARVIS through Tailscale; nothing can call it.
set -euo pipefail
R=$HOME/.local/share/jarvis-agent; UUID=jarvis-desktop@salemabdullah30.github.io; EXT=$HOME/.local/share/gnome-shell/extensions/$UUID
UNIT=$HOME/.config/systemd/user/jarvis-agent.service; SCREEN=$HOME/.config/systemd/user/jarvis-screen.service; HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
die() { echo "Stopped: $*" >&2; exit 1; }
[ "$(id -u)" != 0 ] || die "run it without sudo, as the person who uses this desktop."
enabled() { gsettings get org.gnome.shell enabled-extensions; }
if [ "${1:-}" = --remove ]; then
  systemctl --user disable --now jarvis-agent jarvis-screen 2>/dev/null || true
  gnome-extensions disable $UUID 2>/dev/null || true
  rm -rf "$R" "$EXT" "$UNIT" "$SCREEN"; systemctl --user daemon-reload
  echo "Removed. In the JARVIS app or with \"jarvis devices\" on Server 2, remove this computer there too."; exit 0
fi
[ ! -d /opt/jarvis/app ] || die "this is JARVIS's own server; the agent is for the other computers."
session=$(loginctl show-user "$USER" -p Display --value 2>/dev/null || true)
type=$(loginctl show-session "$session" -p Type --value 2>/dev/null || true)
echo "Here: $(. /etc/os-release; echo "$PRETTY_NAME"), desktop ${XDG_CURRENT_DESKTOP:-unknown}, display ${type:-unknown}, session ${session:-none} of $USER."
command -v gnome-shell >/dev/null || die "this isn't a GNOME desktop, and the agent works through GNOME. Tell JARVIS's developer what the line above says."
[[ $type = wayland || $type = x11 ]] || die "nobody is signed in to the desktop here as $USER. Sign in on its screen first, then run this there."
shell=$(gnome-shell --version | grep -oE '[0-9]+' | head -1)
grep -q "\"$shell\"" "$HERE/$UUID/metadata.json" || die "GNOME $shell isn't one JARVIS's extension knows (46 to 50)."
[ -s "$HERE/server.txt" ] || die "server.txt is missing: unpack the whole package."
SERVER=$(cat "$HERE/server.txt")
timeout 6 bash -c "</dev/tcp/$SERVER/47830" 2>/dev/null || die "JARVIS doesn't answer at $SERVER. Is Tailscale on here?"
need=(); command -v gjs >/dev/null || need+=(gjs); command -v gst-launch-1.0 >/dev/null || need+=(gstreamer1.0-tools)
[ -f /usr/lib/x86_64-linux-gnu/gstreamer-1.0/libgstpipewire.so ] || need+=(gstreamer1.0-pipewire); [ -f /usr/lib/x86_64-linux-gnu/gstreamer-1.0/libgstjpeg.so ] || need+=(gstreamer1.0-plugins-good)
command -v playerctl >/dev/null || need+=(playerctl); command -v wpctl >/dev/null || need+=(wireplumber); command -v tesseract >/dev/null || need+=(tesseract-ocr)
if [ "${1:-}" != --pair ]; then
  mkdir -p "$R" "$(dirname "$EXT")" "$(dirname "$UNIT")"
  systemctl --user stop jarvis-agent 2>/dev/null || true
  [ -f "$SCREEN" ] && cmp -s "$HERE/app/virtual-screen.js" "$R/app/virtual-screen.js" && cmp -s "$HERE/jarvis-screen.service" "$SCREEN" || newscreen=1
  rm -rf "$R/app" "$EXT"; cp -r "$HERE/app" "$R/app"; cp -r "$HERE/$UUID" "$EXT"; cp "$HERE/jarvis-agent.service" "$UNIT"; cp "$HERE/jarvis-screen.service" "$SCREEN"; cp "$HERE/install.sh" "$HERE/server.txt" "$HERE/jarvis-screen.service" "$HERE/jarvis-agent.service" "$R/"; cp -r "$HERE/$UUID" "$R/"
  # GNOME only learns of a new extension at the next login; that it's wanted can be said now.
  now=$(enabled); [[ $now == *"$UUID"* ]] || { [[ $now == *"["*"'"* ]] && gsettings set org.gnome.shell enabled-extensions "${now%]}, '$UUID']" || gsettings set org.gnome.shell enabled-extensions "['$UUID']"; }
  # An extension that was ever turned off stays on a second list, and that one wins.
  off=$(gsettings get org.gnome.shell disabled-extensions)
  [[ $off != *"$UUID"* ]] || gsettings set org.gnome.shell disabled-extensions "$(UUID=$UUID python3 -c 'import ast,os,sys; print([e for e in ast.literal_eval(sys.argv[1]) if e != os.environ["UUID"]])' "$off")"
  gsettings set org.gnome.shell disable-user-extensions false
  gsettings set org.gnome.desktop.interface toolkit-accessibility true   # how JARVIS reads buttons and text
fi
if [ "${1:-}" = --pair ] || [ ! -s "$R/pairing.json" ]; then
  echo; echo "What should JARVIS call this computer?"; read -r -p "Name [Server 1]: " name < /dev/tty; name=${name:-Server 1}
  read -r -p "Do websites or other production services run on it? JARVIS then asks before anything that could stop them. [Y/n] " p < /dev/tty
  read -r -p "May JARVIS look through this computer's own cameras when you ask? [y/N] " c < /dev/tty
  more=(); [[ $p =~ ^[nN] ]] || more+=(--production); [[ ! $c =~ ^[yY] ]] || more+=(--cameras)
  echo; echo "Now the code: in the JARVIS app, or on Server 2 with:  jarvis pair-agent"
  read -r -p "Code: " code < /dev/tty
  JARVIS_HOME=$R "$R/app/jarvis-server" agent pair "$SERVER" "$code" "$name" "${more[@]}" || die "not paired. Get a new code and run: bash $R/install.sh --pair"
fi
systemctl --user daemon-reload; systemctl --user enable -q jarvis-agent jarvis-screen; systemctl --user restart jarvis-agent
# Left alone when it's the same: without a monitor, the windows are on it.
if [ -n "${newscreen:-}" ]; then systemctl --user restart jarvis-screen; else systemctl --user start jarvis-screen; fi
sleep 4; systemctl --user is-active -q jarvis-agent || die "the agent doesn't stay up: journalctl --user -u jarvis-agent -n 20"
echo; echo "Installed; it is connected to JARVIS and starts by itself with this desktop."
[ ${#need[@]} = 0 ] || echo "For everything to work (live screen, sound, media, reading text), also run:  sudo apt install ${need[*]}"
busctl --user call org.gnome.Shell /org/jarvis/Desktop org.jarvis.Desktop Version >/dev/null 2>&1 && echo "Window control works." || echo "One last thing: log out of this desktop and back in once, so the window control starts. Nothing else on this machine is restarted by that."
