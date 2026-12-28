#!/usr/bin/env bash
# Closes JARVIS's server to everything but his own Tailscale devices.
#   sudo ~/jarvis/harden [--block NAME …]   do it. NAME: a Tailscale device that has no business here; it can't open connections to this server any more
#   sudo ~/jarvis/harden --check            only look
#   sudo ~/jarvis/harden --undo             the firewall and SSH as they were before
# In this order: copies of everything it touches, a way back that starts by itself after 10 minutes, then the changes. The way back is only taken off after a NEW
# SSH connection with a key, over Tailscale, has worked, and everything that answered before still answers. Can be run again; nothing is reset.
set -Eeuo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); LIB=/usr/local/lib/jarvis-guard; KEEP=/var/backups/jarvis-harden; WHO=${SUDO_USER:-}
SSHD=/etc/ssh/sshd_config.d/00-jarvis.conf; BACK=jarvis-harden-undo; MINUTES=10
die() { echo "Stopped: $*" >&2; exit 1; }
[ "$(id -u)" = 0 ] && [ -n "$WHO" ] && [ "$WHO" != root ] || die "run it from your own account with sudo."
[ -d /opt/jarvis/app ] || die "this isn't JARVIS's server. Nothing was changed."
ts() { tailscale status --json | python3 -I -c 'import json,sys
d=json.load(sys.stdin); a=sys.argv[1:]
if a[0]=="up": sys.exit(d["BackendState"]!="Running")
if a[0]=="ip": print(next(i for i in d["Self"]["TailscaleIPs"] if "." in i))
if a[0]=="name": print(d["Self"]["DNSName"].rstrip("."))
if a[0]=="peer":
    p=[p for p in d["Peer"].values() if p["DNSName"].split(".")[0].lower()==a[1].lower()]
    if len(p)!=1: sys.exit(1)
    print("\n".join(p[0]["TailscaleIPs"]))' "$@"; }
ts up || die "Tailscale isn't running. Nothing was changed."
IP=$(ts ip); NAME=$(ts name)

code() { local c; c=$(curl -s -m8 -o /dev/null -w '%{http_code}' "$1") || c=000; echo "$c"; }
# name|works (1/0): what has to go on working. Compared before and after.
works() {
  one() { if "${@:2}" >/dev/null 2>&1; then echo "$1|1"; else echo "$1|0"; fi; }
  is() { [ "$(code "$1")" = "$2" ]; }
  one "JARVIS" is http://127.0.0.1:47830/status 200
  one "JARVIS through Tailscale" is "http://$IP:47830/status" 200
  one "Tailscale HTTPS 443 (notifications page)" is "https://$NAME/" 200
  one "Tailscale HTTPS 8443 (n8n's gate)" is "https://$NAME:8443/" 403
  one "Ollama" is http://127.0.0.1:11434/ 200
  one "Whisper" is http://127.0.0.1:8178/ 200
  one "n8n" is http://127.0.0.1:5678/healthz 200
  one "n8n reaches the internet" timeout 20 docker exec n8n wget -q --spider https://www.cloudflare.com/
  one "Containers running" test "$(docker ps -q | wc -l)" -ge 1
  one "Desktop helper" bash -c '</dev/tcp/127.0.0.1/47832'
  one "Room microphone" bash -c "curl -fs -m8 http://127.0.0.1:47830/status | grep -q '\"mic\":true'"
  one "Cameras" bash -c "curl -fs -m8 http://127.0.0.1:47830/status | grep -q '\"connected\":true'"
  one "Another computer's agent is connected" bash -c "for _ in 1 2 3 4 5 6 7 8; do ss -Htn state established '( sport = :47830 )' | grep -qv '127.0.0.1' && exit 0; sleep 1; done; exit 1"
  one "Names and the internet" is https://github.com/ 200
}
ssh_is() { local r; r=$(sshd -T 2>/dev/null); grep -qx "$1" <<< "$r"; }
input() { local r; r=$("$1" -S INPUT); grep -q -- '-P INPUT DROP' <<< "$r" && grep -qE 'ufw6?-before-input' <<< "$r"; }
safe() { # prints what's in force; fails when something isn't
  local bad=0; say() { if "${@:2}" >/dev/null 2>&1; then echo "  ok    $1"; else echo "  FAIL  $1"; bad=1; fi; }
  say "firewall: closed unless allowed (IPv4)" input iptables; say "firewall: closed unless allowed (IPv6)" input ip6tables
  say "firewall comes back after a restart" grep -qx ENABLED=yes /etc/ufw/ufw.conf
  say "containers: closed from outside, whatever Docker publishes" bash -c 'nft list table inet jarvis_edge | grep -q "counter.*drop"'
  say "containers: not one published port beyond this machine" bash -c '! docker ps --format "{{.Ports}}" | grep -qE "(0\.0\.0\.0|\[::\]):[0-9]+->"'
  say "SSH: keys only" bash -c 'sshd -T | grep -qx "passwordauthentication no" && sshd -T | grep -qx "kbdinteractiveauthentication no"'
  say "SSH: never as root" ssh_is "permitrootlogin no"
  say "Tailscale Funnel is off" bash -c '! tailscale serve status --json | grep -A9 AllowFunnel | grep -q true'
  say "security updates by themselves, no restart by itself" bash -c 'apt-config dump | grep -q "Unattended-Upgrade \"1\"" && apt-config dump | grep -q "Automatic-Reboot \"false\""'
  say "security watch is running" bash -c "systemctl is-active -q jarvis-guard.timer && [ \$((\$(date +%s) - \$(stat -c %Y /var/lib/jarvis-guard/beat))) -lt 300 ]"
  return $bad
}

undo() { # the copy in $1; also run by itself from the timer, so only plain steps
  cat <<U
#!/usr/bin/env bash
# The firewall and SSH as they were on $(date '+%F %T').
ufw --force disable
rm -rf /etc/ufw; cp -a "$1/ufw" /etc/ufw; cp -a "$1/default-ufw" /etc/default/ufw
if [ -f "$1/00-jarvis.conf" ]; then cp -a "$1/00-jarvis.conf" $SSHD; else rm -f $SSHD; fi
systemctl reload ssh
systemctl disable --now jarvis-edge.service 2>/dev/null
nft delete table inet jarvis_edge 2>/dev/null
grep -qx ENABLED=yes /etc/ufw/ufw.conf && ufw --force enable
logger -t jarvis-harden "The firewall and SSH are as they were before."
exit 0
U
}

case "${1:-}" in
  --check) echo "Security:"; r=0; safe || r=1; echo "Services:"; works | while IFS='|' read -r n ok; do [ "$ok" = 1 ] && echo "  ok    $n" || echo "  no    $n"; done; echo; ufw status verbose; exit $r;;
  --undo) last=$(find $KEEP -mindepth 2 -maxdepth 2 -name undo.sh 2>/dev/null | sort | head -1); [ -n "$last" ] || die "there's nothing to go back to."   # the first: before any of this
          systemctl stop $BACK.timer 2>/dev/null || true; bash "$last"; echo "The firewall and SSH are as they were before. JARVIS's security watch stays."; exit 0;;
esac
BLOCK=(); while [ $# -gt 0 ]; do [ "$1" = --block ] && [ -n "${2:-}" ] || die "I don't know \"$1\"."; BLOCK+=("$2"); shift 2; done

# ------------------------------------------------------------ before anything changes
CARD=$(ip -4 route show default | awk '{print $5; exit}'); NET=$(ip -4 route show proto kernel scope link dev "$CARD" | awk '{print $1; exit}')
[ -n "$CARD" ] && [ -n "$NET" ] || die "I can't see the home network. Nothing was changed."
[ -s "$(getent passwd "$WHO" | cut -d: -f6)/.ssh/authorized_keys" ] || die "$WHO has no SSH key here, and passwords would be turned off. Nothing was changed."
login() { journalctl --no-pager -o cat -t sshd-session -t sshd --since "$1" 2>/dev/null | grep -E "^Accepted publickey for $WHO from (100\.(6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\.|fd7a:115c:a1e0:)" | tail -1; }
proof=$(login "-14 days") || true; [ -n "$proof" ] || die "no SSH sign-in with a key over Tailscale in the last two weeks. Do one first. Nothing was changed."
echo "SSH with a key over Tailscale has worked: $(sed -E 's/ port.*//' <<< "$proof")"
echo "What works now:"; before=$(works); sed 's/|1$/: yes/; s/|0$/: no/; s/^/  /' <<< "$before"

C=$KEEP/$(date +%Y%m%d-%H%M%S); install -d -m 700 $KEEP "$C"
cp -a /etc/ufw "$C/ufw"; cp -a /etc/default/ufw "$C/default-ufw"; cp -a /etc/ssh "$C/ssh"; [ ! -f $SSHD ] || cp -a $SSHD "$C/"
cp -a /etc/apt/apt.conf.d "$C/apt"; cp -a /etc/group "$C/"; [ ! -f /etc/docker/daemon.json ] || cp -a /etc/docker/daemon.json "$C/"
nft list ruleset > "$C/firewall.nft" 2>/dev/null || true; tailscale serve status --json > "$C/tailscale-serve.json"; sysctl -a > "$C/sysctl" 2>/dev/null || true
undo "$C" > "$C/undo.sh"; chmod 700 "$C/undo.sh"
systemctl stop $BACK.timer 2>/dev/null || true; systemctl reset-failed $BACK.service 2>/dev/null || true
systemd-run --quiet --collect --unit=$BACK --on-active=${MINUTES}min --timer-property=AccuracySec=1s /usr/bin/bash "$C/undo.sh"
systemctl is-active -q $BACK.timer || die "the way back couldn't be set up. Nothing was changed."
echo "Copies are in $C. Unless a new SSH connection works, everything goes back by itself at $(date -d "+$MINUTES min" +%H:%M)."
goback() { trap - ERR INT TERM; echo "Going back: $*" >&2; systemctl stop $BACK.timer 2>/dev/null || true; bash "$C/undo.sh" >/dev/null 2>&1; die "the firewall and SSH are as they were before."; }
trap 'goback "a step failed (line $LINENO)."' ERR; trap 'goback "stopped."' INT TERM
still() { # everything that worked before works
  local after gone; after=$(works); gone=$(comm -23 <(grep '|1$' <<< "$before" | sort) <(grep '|1$' <<< "$after" | sort))
  [ -z "$gone" ] || { sleep 8; after=$(works); gone=$(comm -23 <(grep '|1$' <<< "$before" | sort) <(grep '|1$' <<< "$after" | sort)); }
  [ -z "$gone" ] || goback "after $1 this doesn't answer any more: $(sed 's/|1$//' <<< "$gone" | paste -sd, )."
  echo "  ok    $1; everything still answers"
}

# ------------------------------------------------------------ nothing here can lock anyone out
echo "Changing:"
install -d -m 755 $LIB; install -m 755 "$HERE/guard/watch.py" $LIB/watch.py
printf 'net.ipv4.conf.all.send_redirects=0\nnet.ipv4.conf.default.send_redirects=0\nnet.ipv4.conf.all.accept_redirects=0\nnet.ipv6.conf.all.accept_redirects=0\nnet.ipv6.conf.default.accept_redirects=0\n' > /etc/sysctl.d/90-jarvis.conf
sysctl -q -p /etc/sysctl.d/90-jarvis.conf
install -d /etc/systemd/journald.conf.d; printf '# The log is kept over restarts, up to 2 GB or a year.\n[Journal]\nStorage=persistent\nSystemMaxUse=2G\nMaxRetentionSec=1year\n' > /etc/systemd/journald.conf.d/jarvis.conf
systemctl restart systemd-journald
printf '// Security updates by themselves (Ubuntu does that already); never a restart by itself.\nUnattended-Upgrade::Automatic-Reboot "false";\n' > /etc/apt/apt.conf.d/52jarvis
printf 'APT::Periodic::Update-Package-Lists "1";\nAPT::Periodic::Unattended-Upgrade "1";\n' > /etc/apt/apt.conf.d/20auto-upgrades
# Membership of "lxd" is administrator rights without a password as soon as LXD is installed; it isn't here.
if id -nG "$WHO" | grep -qw lxd && ! command -v lxc >/dev/null; then gpasswd -d "$WHO" lxd >/dev/null; echo "  ok    $WHO is no longer in the group lxd (not used here)"; fi
# The program is root's: nothing that runs as jarvis can change what runs, also on the desktop.
chown root:root /opt/jarvis; chown -R root:root /opt/jarvis/app; chmod -R go-w /opt/jarvis/app
still "system settings"

# ------------------------------------------------------------ containers, apart from ufw: Docker's own rules come before ufw's
for n in "${BLOCK[@]}"; do
  a=$(ts peer "$n") || goback "there's no Tailscale device called \"$n\"."
  ! grep -qF "$(sed -E 's/.* from ([^ ]+) port.*/\1/' <<< "$proof")" <<< "$a" || goback "\"$n\" is the device you sign in from."
  for i in $a; do grep -qs "^$i " $LIB/blocked || echo "$i $n" >> $LIB/blocked; done
done
four=$(grep -shoE '^[0-9.]+ ' $LIB/blocked | tr -d ' ' | paste -sd, || true); six=$(grep -shoE '^[0-9a-f]*:[0-9a-f:]+ ' $LIB/blocked | tr -d ' ' | paste -sd, || true)
cat > $LIB/edge.nft <<N
# Written by harden.sh. New connections from outside never reach a container, and the devices in "blocked" never reach this server.
table inet jarvis_edge
delete table inet jarvis_edge
table inet jarvis_edge {
	chain forward {
		type filter hook forward priority -160; policy accept;
		ct state established,related accept
		iifname "$CARD" counter drop
		iifname "tailscale0" counter drop
		iifname "wl*" counter drop
	}
	chain input {
		type filter hook input priority -160; policy accept;
		ct state established,related accept
$( [ -z "$four" ] || echo "		ip saddr { $four } counter drop"; [ -z "$six" ] || echo "		ip6 saddr { $six } counter drop" )
	}
}
N
nft -c -f $LIB/edge.nft
install -m 644 "$HERE"/guard/jarvis-{edge.service,guard.service,guard.timer} /etc/systemd/system/; systemctl daemon-reload
systemctl enable -q jarvis-edge.service 2>/dev/null; systemctl restart jarvis-edge.service
still "containers closed from outside"

# ------------------------------------------------------------ the firewall
ufw default deny incoming >/dev/null; ufw default allow outgoing >/dev/null
ufw allow in on tailscale0 to any port 22 proto tcp comment 'SSH, Tailscale only' >/dev/null
ufw allow in on tailscale0 to any port 47830 proto tcp comment 'JARVIS: app and agents' >/dev/null
ufw allow in on tailscale0 to any port 443 proto tcp comment 'Tailscale HTTPS: notifications' >/dev/null
ufw allow in on tailscale0 to any port 8443 proto tcp comment 'Tailscale HTTPS: n8n' >/dev/null
ufw allow in on "$CARD" to any port 41641 proto udp comment 'Tailscale itself, encrypted' >/dev/null
ufw allow in on "$CARD" from "$NET" to any port 47840:47847 proto udp comment 'answers to device searches' >/dev/null
ufw logging low >/dev/null; ufw --force enable >/dev/null
input iptables && input ip6tables || goback "the firewall didn't start."
still "firewall"

# ------------------------------------------------------------ SSH
cat > $SSHD.new <<'S'
# Written by scripts/linux/harden.sh. Keys only; the firewall lets in Tailscale only.
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitRootLogin no
MaxAuthTries 4
LoginGraceTime 30
X11Forwarding no
S
chmod 644 $SSHD.new; mv $SSHD.new $SSHD
sshd -t; ssh_is "passwordauthentication no" && ssh_is "permitrootlogin no" && ssh_is "pubkeyauthentication yes" || goback "SSH didn't take the settings."
systemctl reload ssh
still "SSH: keys only, never root"
systemctl enable -q --now jarvis-guard.timer; systemctl start jarvis-guard.service

# ------------------------------------------------------------ and now from outside
from=$(date '+%F %T')
echo; echo ">>> Keep this window open. Now open a SECOND SSH connection to $NAME, with your key."
echo ">>> I'm watching for it. Without one, everything goes back by itself."
for _ in $(seq $((MINUTES * 60 / 2 - 60))); do
  systemctl is-active -q $BACK.timer || { trap - ERR INT TERM; die "it took too long; the firewall and SSH went back."; }
  if new=$(login "$from") && [ -n "$new" ]; then
    systemctl stop $BACK.timer; trap - ERR INT TERM
    echo "It worked: $(sed -E 's/ port.*//' <<< "$new"). The changes stay."; echo; echo "Security:"; safe || true; echo; ufw status verbose
    echo; echo "To go back: sudo ~/jarvis/harden --undo"; exit 0
  fi
  sleep 2
done
goback "no second SSH connection came."
