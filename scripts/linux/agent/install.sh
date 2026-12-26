#!/usr/bin/env bash
# JARVIS's limited agent on another Ubuntu GNOME desktop, one with production on it. Only with the owner's yes; run it there, from the package's folder:
#   sudo bash install.sh "ssh-ed25519 AAAA… " 100.x.y.z     JARVIS's public key for this, and the only address it may come from
#   sudo bash install.sh --remove                            takes all of it away
# Adds: /opt/jarvis-agent, a user service with a memory and processor limit, JARVIS's GNOME extension, and the account jarvis-agent without password, shell, sudo
# or docker, whose key can only reach the agent's two ports on 127.0.0.1. Doesn't touch: Docker, containers, websites, databases, the firewall, sshd's settings,
# and it opens no port to the network. What the agent may do is in AgentLimits.cs: windows, media, volume and web pages; no commands, files, clicks, typing, screenshots, microphone or terminals.
set -euo pipefail
NAME=jarvis-agent; ROOT=/opt/$NAME; UUID=jarvis-desktop@salemabdullah30.github.io; EXT=/usr/share/gnome-shell/extensions/$UUID; WHO=${SUDO_USER:-}
die() { echo "Stopped: $*" >&2; exit 1; }
[ "$(id -u)" = 0 ] && [ -n "$WHO" ] && [ "$WHO" != root ] || die "run it with sudo, from the account that's signed in to the desktop."
uid=$(id -u "$WHO"); as_user() { sudo -u "$WHO" env XDG_RUNTIME_DIR="/run/user/$uid" DBUS_SESSION_BUS_ADDRESS="unix:path=/run/user/$uid/bus" "$@"; }
[ ! -d /opt/jarvis/app ] || die "this is JARVIS's own server; the agent is for another one."
if [ "${1:-}" = --remove ]; then
  as_user systemctl --user disable --now $NAME 2>/dev/null || true
  as_user gnome-extensions disable $UUID 2>/dev/null || true
  rm -rf "$ROOT" "$EXT" /etc/systemd/user/$NAME.service; as_user systemctl --user daemon-reload || true
  if id $NAME >/dev/null 2>&1; then userdel $NAME; fi; rm -rf /var/lib/$NAME
  echo "Removed."; exit 0
fi
KEY=${1:-}; FROM=${2:-}; HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
[[ $KEY =~ ^ssh-ed25519\ [A-Za-z0-9+/=]+(\ [A-Za-z0-9@._-]+)?$ ]] || die "give JARVIS's public key (ssh-ed25519 …) first."
[[ $FROM =~ ^100\.[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "give JARVIS's Tailscale address (100.x.y.z) second."
[ -x "$HERE/app/jarvis-server" ] && [ -s "$HERE/desktop.key" ] || die "run it from the package's folder."
command -v gnome-shell >/dev/null || die "there's no GNOME desktop here."
[ ! -e "$ROOT" ] || die "it's installed already; --remove it first."
free=$(awk '/MemAvailable/ {print int($2/1024)}' /proc/meminfo); [ "$free" -ge 1500 ] || die "only $free MB of memory is free here; production needs it more."
echo "This adds the limited agent for $WHO's desktop on $(hostname). It may use 400 MB of memory and 40 % of one processor core at most."
read -r -p "Type  install  to go on: " yes < /dev/tty; [ "$yes" = install ] || die "nothing was changed."
trap 'echo "That went wrong; take it away with: sudo bash install.sh --remove" >&2' ERR
install -d -m 755 $ROOT $ROOT/config; cp -r "$HERE/app" $ROOT/app; chown -R root:root $ROOT; chmod -R u=rwX,go=rX $ROOT
install -m 600 -o "$WHO" "$HERE/desktop.key" $ROOT/desktop.key
echo '{ "desktop": { "port": 47842, "sound_port": 47844, "limited": true } }' > $ROOT/config/server.json; chmod 644 $ROOT/config/server.json
rm -rf "$EXT"; cp -r "$HERE/$UUID" "$EXT"; chown -R root:root "$EXT"; chmod -R a+rX "$EXT"
useradd --system --home-dir /var/lib/$NAME --create-home --shell /usr/sbin/nologin $NAME
install -d -m 700 -o $NAME -g $NAME /var/lib/$NAME/.ssh
echo "restrict,port-forwarding,permitopen=\"127.0.0.1:47842\",permitopen=\"127.0.0.1:47844\",from=\"$FROM\",command=\"/bin/false\" $KEY" > /var/lib/$NAME/.ssh/authorized_keys
chown $NAME:$NAME /var/lib/$NAME/.ssh/authorized_keys; chmod 600 /var/lib/$NAME/.ssh/authorized_keys
install -m 644 "$HERE/jarvis-agent.service" /etc/systemd/user/$NAME.service
as_user systemctl --user daemon-reload; as_user systemctl --user enable --now $NAME
as_user gnome-extensions enable $UUID 2>/dev/null || true
sshd -T 2>/dev/null | grep -qi '^allowtcpforwarding \(yes\|local\)' || echo "Note: this machine's SSH doesn't allow forwarding, so JARVIS can't reach the agent. I haven't changed that."
echo "Installed. Log out of Ubuntu and back in once, so the window control starts. Then delete this package: it holds the key."
