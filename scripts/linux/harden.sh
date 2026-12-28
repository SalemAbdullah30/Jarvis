#!/usr/bin/env bash
# Closes JARVIS's server to everything but his own Tailscale devices.
#   sudo ~/jarvis/harden [--block NAME …]   do it. NAME: a Tailscale device that has no business here; it can't open connections to this server any more
#   sudo ~/jarvis/harden --check            only look
#   sudo ~/jarvis/harden --watch            only the security watch: install it again and see that it runs
#   sudo ~/jarvis/harden --undo             everything it set as it was before the first time
# In this order: copies of everything it touches, a way back that starts by itself after 10 minutes, then the changes. The way back is only taken off after a NEW
# SSH connection with a key, over Tailscale, has worked, and everything that answered before still answers. Can be run again, also after an attempt that failed:
# until one has succeeded, "before" is always the state before the very first attempt.
set -Eeuo pipefail
export LC_ALL=C   # one order for sort and comm (Ubuntu's sort follows the language, its comm doesn't), and English answers from the tools read here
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

KEYS="net.ipv4.conf.all.send_redirects net.ipv4.conf.default.send_redirects net.ipv4.conf.all.accept_redirects net.ipv4.conf.default.accept_redirects net.ipv6.conf.all.accept_redirects net.ipv6.conf.default.accept_redirects"
UNITS="jarvis-guard.timer jarvis-guard.service jarvis-edge.service"
first() { find $KEEP -mindepth 1 -maxdepth 1 -type d 2>/dev/null | sort | head -1; }
missing() { comm -23 <(grep '|1$' <<< "$1" | sort) <(grep '|1$' <<< "$2" | sort); }   # what worked in $1 and doesn't in $2
undo() { # writes the script that brings back the copy in $1. What isn't in the copy wasn't there. It's also run by the timer, alone, so each step goes on after another failed.
  cat <<U
#!/usr/bin/env bash
export LC_ALL=C; c="$1"
[ -d "\$c/ufw" ] && [ -f "\$c/default-ufw" ] || { echo "the copy in \$c isn't complete; nothing was done"; exit 1; }
put() { if [ -f "\$c/\$1" ]; then install -d "\$(dirname "\$2")"; cp -a "\$c/\$1" "\$2"; else rm -f "\$2"; fi; }
# First what could keep him out.
ufw --force disable
rm -rf /etc/ufw; cp -a "\$c/ufw" /etc/ufw; cp -a "\$c/default-ufw" /etc/default/ufw
put ssh/sshd_config.d/00-jarvis.conf $SSHD; rm -f $SSHD.new; systemctl reload ssh
nft delete table inet jarvis_edge 2>/dev/null
for u in $UNITS; do [ -f "\$c/units/\$u" ] || systemctl disable --now "\$u" 2>/dev/null; put "units/\$u" "/etc/systemd/system/\$u"; done
[ -f "\$c/units/jarvis-guard.timer" ] || rm -f /var/lib/jarvis-guard/beat   # or JARVIS would say the watch has stopped
rm -rf $LIB; [ ! -d "\$c/lib" ] || cp -a "\$c/lib" $LIB
systemctl daemon-reload
[ ! -f "\$c/units/jarvis-edge.service" ] || systemctl restart jarvis-edge.service
if grep -qx ENABLED=yes /etc/ufw/ufw.conf; then ufw --force enable; fi
# Then the rest.
put sysctl.d/90-jarvis.conf /etc/sysctl.d/90-jarvis.conf
for k in $KEYS; do v=\$(sed -n "s/^\$k = //p" "\$c/sysctl"); [ -z "\$v" ] || sysctl -qw "\$k=\$v"; done
put journald/jarvis.conf /etc/systemd/journald.conf.d/jarvis.conf; systemctl restart systemd-journald
put apt/52jarvis /etc/apt/apt.conf.d/52jarvis; put apt/20auto-upgrades /etc/apt/apt.conf.d/20auto-upgrades
if grep -E '^lxd:' "\$c/group" | cut -d: -f4 | tr , '\n' | grep -qx "$WHO"; then id -nG "$WHO" | tr ' ' '\n' | grep -qx lxd || gpasswd -a "$WHO" lxd; fi
logger -t jarvis-harden "Everything harden set is as it was before."
exit 0
U
}

# The security watch only looks and tells; nothing depends on it. So it comes last, and when it doesn't run, that's said, and the firewall and SSH stay as they are.
watch_sees() { # it ran to its end just now, and could read the firewall, the containers' rules and the SSH settings
  python3 -I - /var/lib/jarvis-guard <<'P' || { echo "it ran, but couldn't read the firewall or the SSH settings" >&2; return 1; }
import json, os, sys, time
d = sys.argv[1]
sys.exit(time.time() - os.path.getmtime(d + "/beat") > 60 or json.load(open(d + "/state.json"))["bad"]["blind"] != 0)
P
}
watch_on() {
  if install -d -m 755 $LIB && install -m 755 "$HERE/guard/watch.py" $LIB/watch.py && install -m 644 "$HERE"/guard/jarvis-guard.{service,timer} /etc/systemd/system/ && systemctl daemon-reload \
    && systemctl start jarvis-guard.service && systemctl start jarvis-guard.service && watch_sees && systemctl enable -q --now jarvis-guard.timer; then echo "  ok    security watch: ran twice, and does every minute from now on"; return 0; fi
  systemctl disable -q --now jarvis-guard.timer 2>/dev/null
  echo "  FAIL  the security watch doesn't run, so there are NO security notifications. Everything else is in force. Why:" >&2
  journalctl -u jarvis-guard.service -n 15 --no-pager -o cat >&2; echo "        After it's fixed: sudo ~/jarvis/harden --watch" >&2; return 1
}

exec 9> /run/jarvis-harden.lock; flock -n 9 || die "it's already running in another window."
case "${1:-}" in
  --check) echo "Security:"; r=0; safe || r=1; echo "Services:"; works | while IFS='|' read -r n ok; do [ "$ok" = 1 ] && echo "  ok    $n" || echo "  no    $n"; done; echo; ufw status verbose; exit $r;;
  --watch) [ -f /etc/systemd/system/jarvis-edge.service ] || die "run it without --watch first."; watch_on; exit $?;;
  --undo) one=$(first); [ -n "$one" ] || die "there's nothing to go back to."
          systemctl stop $BACK.timer 2>/dev/null || true
          undo "$one" > $KEEP/undo.sh; bash $KEEP/undo.sh 9>&- || die "that went wrong; see above."; rm -f $KEEP/undo.sh $KEEP/pending $KEEP/*/done
          echo "Everything is as it was before the first time. JARVIS's program files stay root's; \"deploy\" makes them that too."; exit 0;;
esac
BLOCK=(); while [ $# -gt 0 ]; do [ "$1" = --block ] && [ -n "${2:-}" ] || die "I don't know \"$1\"."; BLOCK+=("$2"); shift 2; done

# ------------------------------------------------------------ before anything changes
CARD=$(ip -4 route show default | awk '{print $5; exit}'); NET=$(ip -4 route show proto kernel scope link dev "$CARD" | awk '{print $1; exit}')
[ -n "$CARD" ] && [ -n "$NET" ] || die "I can't see the home network. Nothing was changed."
[ -s "$(getent passwd "$WHO" | cut -d: -f6)/.ssh/authorized_keys" ] || die "$WHO has no SSH key here, and passwords would be turned off. Nothing was changed."
login() { journalctl --no-pager -o cat -t sshd-session -t sshd --since "$1" 2>/dev/null | grep -E "^Accepted publickey for $WHO from (100\.(6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\.|fd7a:115c:a1e0:)" | tail -1; }
proof=$(login "-14 days") || true; [ -n "$proof" ] || die "no SSH sign-in with a key over Tailscale in the last two weeks. Do one first. Nothing was changed."
echo "SSH with a key over Tailscale has worked: $(sed -E 's/ port.*//' <<< "$proof")"
# An attempt that was cut off (a closed window) goes back first, now rather than when its timer runs out.
if systemctl is-active -q $BACK.service; then die "an earlier attempt is going back right now. Try again in a minute."; fi
if systemctl is-active -q $BACK.timer && [ -s $KEEP/pending ]; then
  echo "An earlier attempt wasn't finished; it goes back first."; systemctl stop $BACK.timer; bash "$(cat $KEEP/pending)" > /dev/null 2>&1 9>&- || die "that didn't work: $(cat $KEEP/pending)"
fi
echo "What works now:"; before=$(works); sed 's/|1$/: yes/; s/|0$/: no/; s/^/  /' <<< "$before"

C=$KEEP/$(date +%Y%m%d-%H%M%S); install -d -m 700 $KEEP "$C"
cp -a /etc/ufw "$C/ufw"; cp -a /etc/default/ufw "$C/default-ufw"; cp -a /etc/ssh "$C/ssh"; cp -a /etc/apt/apt.conf.d "$C/apt"; cp -a /etc/sysctl.d "$C/sysctl.d"; cp -a /etc/group "$C/group"
[ ! -d /etc/systemd/journald.conf.d ] || cp -a /etc/systemd/journald.conf.d "$C/journald"; [ ! -d $LIB ] || cp -a $LIB "$C/lib"
install -d "$C/units"; for u in $UNITS; do [ ! -f "/etc/systemd/system/$u" ] || cp -a "/etc/systemd/system/$u" "$C/units/"; done
nft list ruleset > "$C/firewall.nft" 2>/dev/null || true; tailscale serve status --json > "$C/tailscale-serve.json"; sysctl -a > "$C/sysctl" 2>/dev/null || true
# Never succeeded yet: whatever earlier attempts left behind goes too.
BASE=$C; if ! ls $KEEP/*/done >/dev/null 2>&1; then BASE=$(first); fi
undo "$BASE" > "$C/undo.sh"; chmod 700 "$C/undo.sh"; bash -n "$C/undo.sh"; echo "$C/undo.sh" > $KEEP/pending
systemctl stop $BACK.timer 2>/dev/null || true; systemctl reset-failed $BACK.service 2>/dev/null || true
systemd-run --quiet --collect --unit=$BACK --on-active=${MINUTES}min --timer-property=AccuracySec=1s /usr/bin/bash "$C/undo.sh"
systemctl is-active -q $BACK.timer || die "the way back couldn't be set up. Nothing was changed."
echo "Copies are in $C. Unless a new SSH connection works, everything goes back by itself at $(date -d "+$MINUTES min" +%H:%M)."
goback() {
  # With -E the traps also run inside $(…): there it only ends that part, and the script itself decides.
  [ "$BASHPID" = "$$" ] || exit 1
  trap - ERR; trap '' INT TERM HUP; echo "Going back: $*" >&2; systemctl stop $BACK.timer 2>/dev/null || true
  if bash "$C/undo.sh" > "$C/undo.log" 2>&1 9>&-; then rm -f $KEEP/pending; die "everything it set is as it was before."; fi
  die "going back did NOT work completely; see $C/undo.log and run: sudo ~/jarvis/harden --undo"
}
trap 'goback "a step failed (line $LINENO)."' ERR; trap 'goback "stopped."' INT TERM HUP
still() { # everything that worked before works
  local after gone; after=$(works); gone=$(missing "$before" "$after")
  [ -z "$gone" ] || { sleep 8; after=$(works); gone=$(missing "$before" "$after"); }
  [ -z "$gone" ] || goback "after $1 this doesn't answer any more: $(sed 's/|1$//' <<< "$gone" | paste -sd, )."
  echo "  ok    $1; everything still answers"
}

# ------------------------------------------------------------ nothing here can lock anyone out
echo "Changing:"
install -d -m 755 $LIB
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
install -m 644 "$HERE/guard/jarvis-edge.service" /etc/systemd/system/; systemctl daemon-reload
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

# ------------------------------------------------------------ and now from outside
from=$(date '+%F %T')
echo; echo ">>> Keep this window open. Now open a SECOND SSH connection to $NAME, with your key."
echo ">>> I'm watching for it. Without one, everything goes back by itself."
for _ in $(seq $((MINUTES * 60 / 2 - 60))); do
  systemctl is-active -q $BACK.timer || { trap - ERR INT TERM HUP; die "it took too long; everything went back by itself."; }
  if new=$(login "$from") && [ -n "$new" ]; then
    systemctl stop $BACK.timer; trap - ERR INT TERM HUP; touch "$C/done"; rm -f $KEEP/pending
    echo "It worked: $(sed -E 's/ port.*//' <<< "$new"). The firewall, SSH and container settings stay."; echo
    watch_on || true
    echo; echo "Security:"; r=0; safe || r=1; echo; ufw status verbose
    echo; echo "To go back: sudo ~/jarvis/harden --undo"
    [ $r = 0 ] && echo "DONE: everything above is in force." || echo "NOT COMPLETE: what says FAIL above isn't in force; the rest is and stays."; exit $r
  fi
  sleep 2
done
goback "no second SSH connection came."
