#!/usr/bin/env bash
# Puts the JARVIS in this checkout on this server, without GitHub.   sudo bash scripts/linux/deploy.sh          build and install
#                                                                    sudo bash scripts/linux/deploy.sh --undo   the version before it
# Changes only: /opt/jarvis/app, JARVIS's GNOME extension, and GNOME's accessibility switch for you (how JARVIS reads buttons and text).
# First it copies the app, the extension, the settings and what JARVIS remembers to /opt/jarvis/backup/DATE (root's, the last three are
# kept). If the new one doesn't start, the old one goes back by itself. Settings, memory and paired phones aren't touched.
set -Eeuo pipefail   # E: the way back below also counts inside functions
R=/opt/jarvis; UUID=jarvis-desktop@salemabdullah30.github.io; EXT=/usr/share/gnome-shell/extensions/$UUID
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd); WHO=${SUDO_USER:-}
die() { echo "Stopped: $*" >&2; exit 1; }
[ "$(id -u)" = 0 ] && [ -n "$WHO" ] && [ "$WHO" != root ] || die "run it from your own account with sudo."
[ -d $R/app ] || die "JARVIS isn't installed here; use scripts/install-linux.sh first."
uid=$(id -u "$WHO")
as_user() { sudo -u "$WHO" env XDG_RUNTIME_DIR="/run/user/$uid" DBUS_SESSION_BUS_ADDRESS="unix:path=/run/user/$uid/bus" "$@"; }
up() { for _ in $(seq 20); do curl -fs -m2 http://127.0.0.1:47830/status >/dev/null && return 0; sleep 1; done; return 1; }
extension() { rm -rf "$EXT.new"; cp -r "$1" "$EXT.new"; chown -R root:root "$EXT.new"; chmod -R a+rX "$EXT.new"; rm -rf "$EXT"; mv "$EXT.new" "$EXT"; }
back() { # the copy in $1 back in place
  systemctl stop jarvis; rm -rf $R/app; cp -a "$1/app" $R/app
  [ ! -d "$1/extension" ] || extension "$1/extension"
  systemctl start jarvis; as_user systemctl --user restart jarvis-desktop || true; up; }

if [ "${1:-}" = --undo ]; then
  last=$(ls -1d $R/backup/*/ 2>/dev/null | tail -1); [ -n "$last" ] || die "there's no earlier version in $R/backup."
  back "${last%/}" || die "the earlier version doesn't answer: journalctl -u jarvis -n 30"
  echo "The version from before $(basename "$last") is back. Log out of Ubuntu and back in once."; exit 0
fi

NEW=$(sudo -u "$WHO" mktemp -d); trap 'rm -rf "$NEW"' EXIT
echo "Building…"
sudo -u "$WHO" env DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 dotnet publish "$HERE/src/Jarvis.Server/Jarvis.Server.csproj" -c Release -o "$NEW/app" -v quiet > "$NEW/log" 2>&1 || { tail -20 "$NEW/log"; die "the build failed; nothing was changed."; }
[ -s "$NEW/app/jarvis-server.dll" ] && [ -s "$NEW/app/ui-reader.js" ] || die "the build isn't complete; nothing was changed."

B=$R/backup/$(date +%Y%m%d-%H%M%S); install -d -m 700 $R/backup "$B"; chown root:root $R/backup
cp -a $R/app $R/config $R/data "$B/"; [ ! -d "$EXT" ] || cp -a "$EXT" "$B/extension"
echo "Saved the current version in $B."

chown -R jarvis:jarvis "$NEW/app"; rm -rf $R/app.new; cp -a "$NEW/app" $R/app.new
trap 'trap - ERR; echo "That went wrong halfway; putting the old version back." >&2; back "$B"' ERR
systemctl stop jarvis; rm -rf $R/app; mv $R/app.new $R/app; extension "$HERE/scripts/linux/gnome-extension/$UUID"
systemctl start jarvis
trap - ERR
if ! up; then
  journalctl -u jarvis -n 20 --no-pager || true
  back "$B" && die "the new version didn't start. The old one is back and running."
  die "neither version starts. The copy is in $B."
fi
as_user systemctl --user restart jarvis-desktop || echo "The desktop helper didn't restart; it starts at your next login."
as_user gsettings set org.gnome.desktop.interface toolkit-accessibility true || echo "Couldn't turn accessibility on: JARVIS may not see buttons in Firefox."
ls -1d $R/backup/*/ | head -n -3 | xargs -r rm -rf

if ! command -v tesseract >/dev/null; then
  a=""; { true < /dev/tty; } 2>/dev/null && read -r -p "Also install Tesseract (about 5 MB, from Ubuntu), so JARVIS can read windows that don't describe themselves? [y/N] " a < /dev/tty || true
  [[ ! $a =~ ^[Yy] ]] || apt-get install -y -qq tesseract-ocr >/dev/null || echo "Tesseract didn't install; everything else works without it."
fi
echo "JARVIS is updated and running. Log out of Ubuntu and back in once (on the TV): then he can move and arrange windows."
echo "To go back:  sudo bash $HERE/scripts/linux/deploy.sh --undo"
