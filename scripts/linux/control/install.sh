#!/usr/bin/env bash
# Lets JARVIS read logs, and start, stop and restart ONLY what you approve on this machine.
#   sudo bash install.sh local                                          on JARVIS's own server
#   sudo bash install.sh "ssh-ed25519 AAAA… jarvis-control" 100.x.y.z   on another one (JARVIS's key, and the only address it may come from)
#   sudo bash install.sh --remove                                       takes all of it away
# What it adds, and nothing else changes (no container, no sshd or Tailscale setting, no new port):
#   - /etc/jarvis-control/allowed: what JARVIS may do, by exact name. Root's file. At first: the containers' logs, nothing else.
#   - jarvis-control.socket: a door on this machine only. Behind it one fixed program takes one line ("restart container NAME"), looks it
#     up in that list, and does that. It has no shell, no network, and stops itself after two minutes.
#   - on another machine: the account jarvis-control, without password, sudo or docker; its key can only talk to that door.
#   - the command "sudo jarvis-control": approve and withdraw, and the main switch for changes, which starts OFF.
set -euo pipefail
NAME=jarvis-control; LIB=/usr/local/lib/$NAME; ETC=/etc/$NAME; HOME_DIR=/var/lib/$NAME; CLI=/usr/local/sbin/$NAME
[ "$(id -u)" = 0 ] || { echo "Run it with sudo."; exit 1; }

if [ "${1:-}" = --remove ]; then
  [ ! -x "$CLI" ] || "$CLI" test off >/dev/null 2>&1 || true
  systemctl disable --now $NAME.socket 2>/dev/null || true
  rm -f /etc/systemd/system/$NAME.socket "/etc/systemd/system/$NAME@.service"; systemctl daemon-reload
  if id $NAME >/dev/null 2>&1; then userdel $NAME; fi
  rm -rf "$LIB" "$ETC" "$HOME_DIR" "$CLI" /run/$NAME
  echo "Removed."; exit 0
fi

KEY=${1:-}; FROM=${2:-}
if [ "$KEY" = local ]; then
  getent group jarvis >/dev/null || { echo "\"local\" is for the server JARVIS runs on."; exit 1; }
  GROUP=jarvis
else
  [[ $KEY =~ ^ssh-ed25519\ [A-Za-z0-9+/=]+(\ [A-Za-z0-9@._-]+)?$ ]] || { echo "Give JARVIS's public key (ssh-ed25519 …) as the first argument, or \"local\"."; exit 1; }
  [[ $FROM =~ ^100\.[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Give JARVIS's Tailscale address (100.x.y.z) as the second argument."; exit 1; }
  command -v python3 >/dev/null || { echo "python3 is needed here."; exit 1; }
  GROUP=$NAME
fi

install -d -m 755 "$LIB" "$ETC"
cat > "$LIB/act" <<'ACT'
#!/bin/bash
# One request, one line, one answer. Everything is checked here again, so a mistake or a break-in on JARVIS's side can't do more than the list allows.
#   1 list | 1 logs KIND NAME LINES | 1 prepare VERB KIND NAME | 1 do TOKEN VERB KIND NAME
set -uf -o pipefail
PATH=/usr/sbin:/usr/bin:/sbin:/bin; LC_ALL=C; export PATH LC_ALL
ETC=/etc/jarvis-control; RUN=/run/jarvis-control; SYSTEMCTL=(systemctl); JOURNAL=(journalctl -u); DOCKER=(docker); MINUID=1000
# Never changed, even if the list says so: these keep the machine reachable and JARVIS himself honest.
NEVER='^(ssh|sshd|tailscaled|docker|containerd|dbus|dbus-broker|polkit|systemd-.*|init|NetworkManager|networking|ufw|gdm3?|user@.*|jarvis|jarvis-control.*|jarvis-monitor)$'
say() { printf '%s\n' "$1"; }
stop() { say "error|$1|${2:-}"; exit 0; }
have() { command -v "${DOCKER[0]}" >/dev/null 2>&1; }

may() { # VERB KIND NAME: is it in the list?
  local k n verbs
  while read -r k n verbs; do
    [[ $k == "$2" && ( $n == "$3" || $n == '*' && $1 == logs ) && " $verbs " == *" $1 "* ]] && return 0
  done < "$ETC/allowed"
  return 1
}
changes() { [ -e "$ETC/changes-on" ] || [ "$1" = jarvis-test ]; }   # the test pair works while the switch is still off

# "state|health|mark": the mark is another one after every start.
look() {
  local s
  case $1 in
    container) s=$(timeout 8 "${DOCKER[@]}" container inspect -f '{{.State.Status}}|{{if .State.Health}}{{.State.Health.Status}}{{end}}|{{.State.StartedAt}}' -- "$2" 2>/dev/null) || return 1; say "$s" ;;
    service) s=$(timeout 8 "${SYSTEMCTL[@]}" show -p LoadState -p ActiveState -p InvocationID -- "$2.service" 2>/dev/null) || return 1
      [[ $s == *LoadState=loaded* ]] || return 1
      local a=${s#*ActiveState=} i=${s#*InvocationID=}; a=${a%%$'\n'*}; i=${i%%$'\n'*}
      case $a in active|reloading) a=running ;; inactive) a=stopped ;; esac; say "$a||$i" ;;
    app) [ -n "$(pids "$2")" ] && say "running||" || say "stopped||" ;;
  esac
}
pids() { # an app of a person on this machine: never the system's, never one inside a container
  local p u
  for p in $(pgrep -x -- "${1:0:15}"); do
    u=$(stat -c %u "/proc/$p" 2>/dev/null) || continue
    [ "$u" -ge "$MINUID" ] && [ "$u" -lt 60000 ] && ! grep -qE 'docker|containerd|libpod' "/proc/$p/cgroup" 2>/dev/null && echo "$p"
  done
}
note() { logger -t jarvis-control -- "$1" 2>/dev/null || true; }

IFS= read -r -t 5 -n 300 line || [ -n "${line:-}" ] || exit 0
[[ $line =~ ^[A-Za-z0-9\ _.@-]+$ ]] || stop bad
read -r version verb a b c d rest <<<"$line"
[ "$version" = 1 ] && [ -z "${rest:-}" ] || stop bad
only() { [ -z "$1" ] || stop bad; }   # words too many: not a request it knows
named() { [[ $1 =~ ^(container|service|app)$ && $2 =~ ^[A-Za-z0-9][A-Za-z0-9_.@-]{0,100}$ ]] || stop bad; }

case $verb in
  list)
    only "${a:-}"; say "jarvis-control|1"; [ -e "$ETC/changes-on" ] && say "changes|on" || say "changes|off"
    verbs() { local v out=; for v in logs start stop restart close; do may $v "$1" "$2" && { [ $v = logs ] || changes "$2"; } && out="$out,$v"; done; echo "${out#,}"; }
    if have; then
      timeout 8 "${DOCKER[@]}" ps -a --format '{{.Names}}|{{.State}}|{{.Status}}' 2>/dev/null | while IFS='|' read -r n s status; do
        v=$(verbs container "$n"); [ -n "$v" ] || continue
        h=; [[ $status =~ \((healthy|unhealthy)\) ]] && h=${BASH_REMATCH[1]}
        say "target|container|$n|$v|$s|$h"
      done
    fi
    while read -r k n _; do
      [[ $k =~ ^(service|app)$ && $n =~ ^[A-Za-z0-9] ]] || continue
      s=$(look "$k" "$n") || s="missing||"; IFS='|' read -r s h _ <<<"$s"; say "target|$k|$n|$(verbs "$k" "$n")|$s|$h"
    done < "$ETC/allowed" ;;
  logs)
    only "${d:-}"; named "$a" "$b"; [[ ${c:-} =~ ^[0-9]{1,3}$ ]] || stop bad; may logs "$a" "$b" || stop "not allowed"
    say "logs|$a|$b"
    { if [ "$a" = container ]; then timeout 10 "${DOCKER[@]}" logs --timestamps --since 24h --tail "$c" -- "$b" 2>&1
      else timeout 10 "${JOURNAL[@]}" "$b.service" --since -24h -n "$c" -o short-iso --no-pager -q 2>&1; fi; } |
      tr -d '\000-\010\013-\037\177' | cut -c1-500 | tail -c 100000 | sed 's/^/log|/' ;;
  prepare)
    [[ $a =~ ^(start|stop|restart|close)$ ]] || stop bad; only "${d:-}"; named "$b" "${c:-}"
    may "$a" "$b" "$c" || stop "not allowed"; changes "$c" || stop "changes off"
    [ "$b" = service ] && [[ $c =~ $NEVER ]] && stop protected
    state=$(look "$b" "$c") || stop missing
    find "$RUN" -maxdepth 1 -type f -name '????????????????????????????????' -mmin +2 -delete 2>/dev/null
    token=$(head -c 16 /dev/urandom | od -An -tx1 | tr -d ' \n')
    ( umask 077; echo "$a $b $c" > "$RUN/$token" ) || stop "no room"
    IFS='|' read -r s h _ <<<"$state"; say "ready|$token|$s|$h" ;;
  do)
    [[ $a =~ ^[0-9a-f]{32}$ && $b =~ ^(start|stop|restart|close)$ ]] || stop bad; named "$c" "${d:-}"
    exec 9>"$RUN/lock"; flock -w 20 9 || stop busy
    # The yes he gave: for this one action, once, for two minutes.
    [ -f "$RUN/$a" ] && [ -z "$(find "$RUN/$a" -mmin +2)" ] && [ "$(cat "$RUN/$a")" = "$b $c $d" ] || { rm -f "$RUN/$a"; stop "not confirmed"; }
    rm -f "$RUN/$a"
    may "$b" "$c" "$d" || stop "not allowed"; changes "$d" || stop "changes off"
    [ "$c" = service ] && [[ $d =~ $NEVER ]] && stop protected
    before=$(look "$c" "$d") || stop missing; note "$b $c $d: begins (${before%%|*})"
    case $c in
      container) wait=(); [ "$b" = start ] || wait=(-t 30); timeout 45 "${DOCKER[@]}" "$b" "${wait[@]}" -- "$d" >/dev/null 2>&1 ;;
      service) timeout 45 "${SYSTEMCTL[@]}" --no-ask-password "$b" -- "$d.service" >/dev/null 2>&1 ;;
      # Asked to close, as when he logs out; it may still ask about unsaved work. Never forced.
      app) all=" $(pids "$d" | tr '\n' ' ')"; for p in $all; do [[ $all == *" $(awk '/^PPid:/{print $2}' "/proc/$p/status" 2>/dev/null) "* ]] || kill -TERM "$p" 2>/dev/null; done ;;
    esac
    code=$?
    # What it's really like now, not what the command said.
    good=no; since=0; down=0
    for _ in $(seq 45); do
      now=$(look "$c" "$d") || now="missing||"; IFS='|' read -r s h m <<<"$now"
      if [ "$b" = start ] || [ "$b" = restart ]; then
        if [ "$s" = running ] && { [ "$b" = start ] || [ "$m" != "${before##*|}" ]; }; then
          [ "$m" = "${mark:-}" ] && since=$((since + 1)) || since=0; mark=$m
          # Still the same start after three seconds: it isn't falling over and coming back. A health check gets longer.
          if [ $since -ge 3 ] && [ "$h" != starting ]; then [ "$h" = unhealthy ] || good=yes; break; fi
          [ $since -ge 3 ] && good=yes
        else # not up: a failed command won't get better, and eight seconds down is down
          since=0; good=no; down=$((down + 1)); [ "$code" != 0 ] || [ $down -ge 8 ] && break
        fi
      else
        case $s in stopped|exited|failed) good=yes; break ;; esac
        [ "$code" != 0 ] && [ "$c" != app ] && break
      fi
      sleep 1
    done
    note "$b $c $d: $good ($s ${h:-})"; say "did|$good|${before%%|*}|$s|$h" ;;
  *) stop bad ;;
esac
ACT
cat > "$CLI" <<'CLI'
#!/bin/bash
# What JARVIS may do on this machine.
set -uf -o pipefail
ETC=/etc/jarvis-control; LIST=$ETC/allowed; T=jarvis-test
[ "$(id -u)" = 0 ] || { echo "Run it with sudo."; exit 1; }
usage() { cat <<'U'
sudo jarvis-control list                                   what JARVIS may do here
sudo jarvis-control allow container NAME restart           approve (logs, start, stop, restart; for an app: close)
sudo jarvis-control allow service NAME logs start stop restart
sudo jarvis-control allow app firefox close
sudo jarvis-control deny container NAME                    withdraw everything for that one
sudo jarvis-control changes on [MACHINE...]                the main switch; MACHINE: tailnet machines that must not reach this one's SSH
sudo jarvis-control check MACHINE...                       whether those can reach this one's SSH now
sudo jarvis-control changes off                            back to looking only, at once
sudo jarvis-control test on | off                          a harmless test container and service (they go by themselves after 30 minutes)
sudo journalctl -t jarvis-control                          everything he did here
U
}
drop() { local t; t=$(mktemp "$ETC/.new.XXXX"); awk -v k="$1" -v n="$2" '!($1 == k && $2 == n)' "$LIST" > "$t"; chmod 644 "$t"; mv "$t" "$LIST"; }
# Asks Tailscale itself what its rules let through to this machine. Anything unclear counts as "not safe".
apart() {
    local m bad=0
    for m in "$@"; do
      { tailscale status --json; tailscale debug netmap; } 2>/dev/null | python3 -I -c '
import ipaddress as ip, json, sys
want, text, d, docs = sys.argv[1].lower(), sys.stdin.read().strip(), json.JSONDecoder(), []
while text:
    v, end = d.raw_decode(text); docs.append(v); text = text[end:].strip()
status, net = docs
peer = [p for p in (status.get("Peer") or {}).values() if want in (p["HostName"].lower(), p["DNSName"].split(".")[0].lower())]
if len(peer) != 1: sys.exit(f"there is no single machine called {want} in the tailnet")
addresses, me = [ip.ip_address(a) for a in peer[0]["TailscaleIPs"]], [ip.ip_address(a) for a in status["Self"]["TailscaleIPs"]]
rules = net.get("PacketFilter")
if not isinstance(rules, list) or not rules: sys.exit("Tailscale did not show its rules")
def inside(a, n): return n == "*" or a in ip.ip_network(n, strict=False)
for r in rules:
    srcs, dsts = r.get("Srcs"), r.get("Dsts")
    if srcs is None or dsts is None and not r.get("Caps"): sys.exit("I do not understand the rules Tailscale showed")
    if any(inside(a, s) for a in addresses for s in srcs):
        for x in dsts or []:
            if x["Ports"]["First"] <= 22 <= x["Ports"]["Last"] and any(inside(a, x["Net"]) for a in me): sys.exit(f"{want} can reach SSH on this machine")
' "$m" && echo "ok   $m can't reach SSH here" || bad=1
    done
    return $bad
}
case ${1:-} in
  list) [ -e "$ETC/changes-on" ] && echo "Changes: on" || echo "Changes: off (looking only)"; grep -vE '^ *(#|$)' "$LIST" ;;
  allow)
    k=${2:-}; n=${3:-}; shift 3 2>/dev/null || { usage; exit 1; }
    [[ $k =~ ^(container|service|app)$ ]] && [[ $n =~ ^[A-Za-z0-9][A-Za-z0-9_.@-]{0,100}$ || $n == '*' && "$*" == logs ]] && [ $# -gt 0 ] || { usage; exit 1; }
    n=${n%.service}
    for v in "$@"; do case $k:$v in container:logs|container:start|container:stop|container:restart|service:logs|service:start|service:stop|service:restart|app:close) ;; *) echo "\"$v\" isn't something that can be approved for a $k."; exit 1 ;; esac; done
    # A name that isn't here is a typo, not an approval.
    if [ "$n" != '*' ]; then case $k in
      container) docker container inspect -- "$n" >/dev/null 2>&1 || { echo "There's no container called $n here."; exit 1; } ;;
      service) [ "$(systemctl show -p LoadState --value -- "$n.service")" = loaded ] || { echo "There's no service called $n here."; exit 1; } ;;
    esac; fi
    drop "$k" "$n"; echo "$k $n $*" >> "$LIST"; echo "JARVIS may now: $* ($k $n)"; [ -e "$ETC/changes-on" ] || echo "Changes are still off: sudo jarvis-control changes on" ;;
  deny) [ $# = 3 ] || { usage; exit 1; }; drop "$2" "$3"; echo "Withdrawn: $2 $3" ;;
  changes)
    if [ "${2:-}" = off ]; then rm -f "$ETC/changes-on"; echo "Changes: off."; exit 0; fi
    [ "${2:-}" = on ] || { usage; exit 1; }; shift 2
    apart "$@" || { echo "Changes stay off. First fix that in Tailscale's access rules (login.tailscale.com > Access controls)."; exit 1; }
    touch "$ETC/changes-on"; echo "Changes: on, for what's in the list only." ;;
  check) shift; [ $# -gt 0 ] || { usage; exit 1; }; apart "$@" ;;
  test)
    clean() {
      systemctl stop $T-cleanup.timer 2>/dev/null; docker rm -f $T >/dev/null 2>&1; docker rmi $T:local >/dev/null 2>&1
      systemctl stop $T.service 2>/dev/null; rm -f /run/systemd/system/$T.service; systemctl daemon-reload; systemctl reset-failed $T.service 2>/dev/null; drop container $T; drop service $T; }
    if [ "${2:-}" = off ]; then clean; echo "The test pair is gone."; exit 0; fi
    [ "${2:-}" = on ] || { usage; exit 1; }; clean
    # The timer first: whatever happens next, it's gone in half an hour.
    systemd-run -q --collect --on-active=30min --unit=$T-cleanup "$0" test off || exit 1
    printf '[Unit]\nDescription=Harmless test for JARVIS\n[Service]\nExecStart=/bin/sh -c "echo the test service is up; echo ERROR: a made-up error, password=hunter2; exec sleep infinity"\nDynamicUser=yes\nMemoryMax=16M\n' > /run/systemd/system/$T.service
    systemctl daemon-reload; systemctl start $T.service && drop service $T && echo "service $T logs start stop restart" >> "$LIST"; echo "Test service: $(systemctl is-active $T.service)"
    box=$(command -v busybox || true)
    if command -v docker >/dev/null && [ -n "$box" ] && file -L "$box" 2>/dev/null | grep -q 'statically linked'; then
      # Made here from this machine's own busybox: nothing is downloaded. No network, no rights, 16 MB at most.
      tar -C "$(dirname "$(readlink -f "$box")")" -c "$(basename "$(readlink -f "$box")")" | docker import - $T:local >/dev/null &&
        docker run -d --name $T --network none --read-only --cap-drop ALL --security-opt no-new-privileges --memory 16m --pids-limit 16 $T:local "/$(basename "$(readlink -f "$box")")" sh -c 'trap "exit 0" TERM; echo the test container is up; while :; do /busybox sleep 1; done' >/dev/null &&
        echo "container $T logs start stop restart" >> "$LIST" && echo "Test container: $(docker container inspect -f '{{.State.Status}}' $T)" || echo "Test container: couldn't be made"
    else echo "Test container: skipped (no static busybox here)"; fi ;;
  *) usage; [ $# = 0 ] ;;
esac
CLI
cat > "$LIB/ask" <<'ASK'
#!/usr/bin/python3 -I
# All JARVIS's key can do here: hand one line to the door, and pass its answer back.
import os, socket, sys
s = socket.socket(socket.AF_UNIX); s.settimeout(125); s.connect("/run/jarvis-control.sock")
s.sendall(os.environ.get("SSH_ORIGINAL_COMMAND", "")[:300].split("\n")[0].encode("ascii", "replace") + b"\n")
while part := s.recv(65536): sys.stdout.buffer.write(part)
ASK
chmod 755 "$LIB/act" "$LIB/ask" "$CLI"
if [ ! -f "$ETC/allowed" ]; then
  printf '%s\n' "# What JARVIS may do on this machine. Change it with: sudo jarvis-control allow | deny" > "$ETC/allowed"
  if command -v docker >/dev/null; then echo "container * logs" >> "$ETC/allowed"; fi
fi
chmod 644 "$ETC/allowed"

if [ "$KEY" != local ]; then
  id $NAME >/dev/null 2>&1 || useradd --system --user-group --home-dir "$HOME_DIR" --no-create-home --shell /bin/sh $NAME
  usermod -p '*' $NAME   # no password works; keys still do
  install -d -m 755 "$HOME_DIR" "$HOME_DIR/.ssh"
  echo "restrict,from=\"$FROM\",command=\"$LIB/ask\" $KEY" > "$HOME_DIR/.ssh/authorized_keys"
  chmod 644 "$HOME_DIR/.ssh/authorized_keys"   # root's file: the account itself can't change it
fi

cat > /etc/systemd/system/$NAME.socket <<U
[Unit]
Description=The door for JARVIS's approved actions (this machine only)

[Socket]
ListenStream=/run/$NAME.sock
SocketUser=root
SocketGroup=$GROUP
SocketMode=0660
Accept=yes
MaxConnections=4

[Install]
WantedBy=sockets.target
U
cat > "/etc/systemd/system/$NAME@.service" <<U
[Unit]
Description=One approved action or look for JARVIS
CollectMode=inactive-or-failed

[Service]
ExecStart=$LIB/act
StandardInput=socket
StandardOutput=socket
StandardError=journal
RuntimeMaxSec=120
RuntimeDirectory=$NAME
RuntimeDirectoryMode=0700
RuntimeDirectoryPreserve=yes
MemoryMax=128M
TasksMax=128
# KILL: to ask an app of a person to close. SYS_ADMIN: systemd before version 256 wants to see it before it starts or stops a service.
CapabilityBoundingSet=CAP_KILL CAP_SYS_ADMIN
NoNewPrivileges=true
PrivateNetwork=true
PrivateTmp=true
ProtectHome=true
ProtectSystem=strict
ProtectKernelTunables=true
ProtectKernelModules=true
ProtectControlGroups=true
RestrictAddressFamilies=AF_UNIX
RestrictNamespaces=true
U
systemctl daemon-reload; systemctl enable -q $NAME.socket; systemctl restart $NAME.socket
echo "Done. This is what JARVIS may do here now:"; "$CLI" list
if [ "$KEY" != local ] && sshd -T 2>/dev/null | grep -qiE '^allow(users|groups) '; then echo; echo "Note: sshd only lets listed accounts in (AllowUsers/AllowGroups), so $NAME needs adding there."; fi
