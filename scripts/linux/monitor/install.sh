#!/usr/bin/env bash
# Lets JARVIS read what Netdata doesn't have on this machine: the graphics card, and the names and health of the containers.
#   sudo bash install.sh "ssh-ed25519 AAAA… jarvis-monitor" 100.x.y.z     (JARVIS's key, and the only address it may come from)
#   sudo bash install.sh --remove                                          (takes all of it away)
# What it adds, and nothing else changes (no container, no Netdata, no sshd or Tailscale setting, no new port):
#   - the account jarvis-monitor: no password, no sudo, no docker group. Its key runs one fixed report; it can't get a shell or forward.
#   - jarvis-monitor.service: "docker ps" every 15 seconds, kept in /run for that report. It has no network and no capabilities.
set -euo pipefail
NAME=jarvis-monitor; LIB=/usr/local/lib/$NAME; HOME_DIR=/var/lib/$NAME; UNIT=/etc/systemd/system/$NAME.service
[ "$(id -u)" = 0 ] || { echo "Run it with sudo."; exit 1; }

if [ "${1:-}" = --remove ]; then
  systemctl disable --now $NAME 2>/dev/null || true
  rm -f "$UNIT"; systemctl daemon-reload
  if id $NAME >/dev/null 2>&1; then userdel $NAME; fi
  rm -rf "$LIB" "$HOME_DIR"
  echo "Removed."; exit 0
fi

KEY=${1:-}; FROM=${2:-}
[[ $KEY =~ ^ssh-ed25519\ [A-Za-z0-9+/=]+(\ [A-Za-z0-9@._-]+)?$ ]] || { echo "Give JARVIS's public key (ssh-ed25519 …) as the first argument."; exit 1; }
[[ $FROM =~ ^100\.[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Give JARVIS's Tailscale address (100.x.y.z) as the second argument."; exit 1; }

install -d -m 755 "$LIB"
cat > "$LIB/report" <<'R'
#!/bin/sh
# One fixed, read-only report. It takes no input: what the caller asks for is ignored.
PATH=/usr/bin:/bin; LC_ALL=C; export PATH LC_ALL
echo "jarvis-monitor|1"
echo "time|$(date +%s)"
if command -v nvidia-smi >/dev/null; then
  timeout 4 nvidia-smi --query-gpu=name,utilization.gpu,temperature.gpu,memory.used,memory.total --format=csv,noheader,nounits 2>/dev/null | grep -v -i 'failed\|error' | sed 's/, /|/g; s/^/gpu|/'
fi
timeout 3 df -lPB1 -x tmpfs -x devtmpfs -x overlay -x squashfs -x efivarfs 2>/dev/null | awk 'NR > 1 && $6 !~ /^\/(boot|snap|var\/lib\/docker)/ { print "disk|" $6 "|" $3 "|" $4 "|" $2 }'
timeout 3 systemctl list-units --type=service --state=failed --plain --no-legend --no-pager 2>/dev/null | awk '{ print "failed|" $1 }'
cat /run/jarvis-monitor/containers 2>/dev/null
exit 0
R
cat > "$LIB/collect" <<'C'
#!/bin/sh
# Every 15 seconds: the containers' ids, names, states and health. "docker ps" only.
umask 022
while :; do
  if timeout 10 docker ps -a --no-trunc --format 'container|{{.ID}}|{{.Names}}|{{.State}}|{{.Status}}' > /run/jarvis-monitor/new 2>/dev/null; then
    { echo "collected|$(date +%s)"; cat /run/jarvis-monitor/new; } > /run/jarvis-monitor/next && mv /run/jarvis-monitor/next /run/jarvis-monitor/containers
  fi
  sleep 15
done
C
chmod 755 "$LIB/report" "$LIB/collect"

id $NAME >/dev/null 2>&1 || useradd --system --home-dir "$HOME_DIR" --no-create-home --shell /bin/sh $NAME
usermod -p '*' $NAME   # no password works; keys still do
install -d -m 755 "$HOME_DIR" "$HOME_DIR/.ssh"
echo "restrict,from=\"$FROM\",command=\"$LIB/report\" $KEY" > "$HOME_DIR/.ssh/authorized_keys"
chmod 644 "$HOME_DIR/.ssh/authorized_keys"   # root's file: the account itself can't change it

if command -v docker >/dev/null; then
  cat > "$UNIT" <<U
[Unit]
Description=Names and health of the containers, for JARVIS's read-only report
After=docker.service

[Service]
ExecStart=$LIB/collect
Restart=always
RestartSec=30
RuntimeDirectory=$NAME
Nice=15
MemoryMax=64M
CapabilityBoundingSet=
NoNewPrivileges=true
PrivateNetwork=true
PrivateTmp=true
ProtectHome=true
ProtectSystem=strict
ProtectKernelTunables=true
RestrictAddressFamilies=AF_UNIX

[Install]
WantedBy=multi-user.target
U
  systemctl daemon-reload; systemctl enable -q $NAME; systemctl restart $NAME; sleep 2
fi
echo "Done. This is all JARVIS can read here:"; echo
runuser -u $NAME -- "$LIB/report" | cut -c1-110 | head -40
if sshd -T 2>/dev/null | grep -qiE '^allow(users|groups) '; then echo; echo "Note: sshd only lets listed accounts in (AllowUsers/AllowGroups), so $NAME needs adding there."; fi
