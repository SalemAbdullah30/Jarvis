#!/usr/bin/env bash
# Tests the helper without root and without touching anything real: your own systemd runs a throwaway service, a stand-in plays Docker.
# bash test.sh          everything takes under a minute and is cleaned up, also when it fails
# bash test.sh door DIR leaves the door open at DIR/door.sock until DIR/stop appears (for trying JARVIS himself against it)
set -uo pipefail
HERE=$(cd "$(dirname "$0")" && pwd); D=${2:-$(mktemp -d)}; mkdir -p "$D/etc" "$D/run" "$D/box"; chmod 700 "$D/run"; bad=0
UNITS=$HOME/.config/systemd/user; U=jarvis-selftest; made=; [ -d "$UNITS" ] || { mkdir -p "$UNITS"; made=1; }
APP=jvselftestapp; app=; door=
cleanup() {
  [ -z "$door" ] || kill "$door" 2>/dev/null; [ -z "$app" ] || kill "$app" 2>/dev/null
  systemctl --user stop $U 2>/dev/null; rm -f "$UNITS/$U.service"; systemctl --user daemon-reload; systemctl --user reset-failed $U 2>/dev/null
  [ -z "$made" ] || rmdir "$UNITS" 2>/dev/null; rm -rf "$D"
}
trap cleanup EXIT; trap 'exit 1' INT TERM

awk "/<<'ACT'\$/{p=1;next} \$0==\"ACT\"{p=0} p" "$HERE/install.sh" |
  sed -e "s|^ETC=.*|ETC=$D/etc; RUN=$D/run; SYSTEMCTL=(systemctl --user); JOURNAL=(journalctl --user -u); DOCKER=($D/docker); MINUID=$(id -u)|" -e 's/-mmin +2/-mmin +${AGE:-2}/' > "$D/act"
cat > "$D/docker" <<'S'
#!/bin/bash
# Docker's stand-in: a container is a file with its state, health and start.
B=$(dirname "$0")/box; verb=$1; n=${!#}
case $verb in
  ps) for f in "$B"/*; do IFS='|' read -r s h _ < "$f"; echo "$(basename "$f")|$s|Up 2 hours${h:+ ($h)}"; done ;;
  container) [ -f "$B/$n" ] && cat "$B/$n" ;;
  logs) [ -f "$B/$n" ] && printf '2026-12-25T00:00:01Z starting\n2026-12-25T00:00:02Z ERROR: no database \033[31mred\033[0m\n' ;;
  stop) echo "exited||old" > "$B/$n" ;;
  start|restart) case $n in broken) echo "exited||$RANDOM" > "$B/$n" ;; sick) echo "running|unhealthy|$RANDOM" > "$B/$n" ;; *) echo "running|healthy|$RANDOM$RANDOM" > "$B/$n" ;; esac ;;
esac
S
chmod +x "$D/act" "$D/docker"
for c in web broken sick locked; do echo "running|healthy|first" > "$D/box/$c"; done
printf '[Service]\nExecStart=/bin/sh -c "echo hello from the test; exec sleep infinity"\n' > "$UNITS/$U.service"; systemctl --user daemon-reload; systemctl --user start $U
cp /bin/bash "$D/$APP"; "$D/$APP" -c 'while :; do sleep 1; done' & app=$!
printf '%s\n' '# test' 'container * logs' 'container web logs start stop restart' 'container broken restart' 'container sick restart' "service $U logs start stop restart" 'service ssh restart' "app $APP close" 'service gone restart' > "$D/etc/allowed"; touch "$D/etc/changes-on"

if [ "${1:-}" = door ]; then
  systemd-socket-activate -E XDG_RUNTIME_DIR -E DBUS_SESSION_BUS_ADDRESS -l "$D/door.sock" --accept --inetd "$D/act" >/dev/null 2>&1 & door=$!
  for _ in $(seq 900); do [ -e "$D/stop" ] && break; sleep 1; done; exit 0
fi

q() { printf '%s\n' "$1" | "$D/act"; }
t() { local got; got=$(q "$2"); if grep -qE -- "$3" <<<"$got"; then echo "ok   $1"; else echo "FAIL $1: $2 -> $got"; bad=1; fi; }
yes() { local k; k=$(q "1 prepare $1" | cut -d'|' -f2); q "1 do $k $1"; }
y() { local got; got=$(yes "$2"); if grep -qE -- "$3" <<<"$got"; then echo "ok   $1"; else echo "FAIL $1: $2 -> $got"; bad=1; fi; }

t "lists what may be done"             "1 list" "^target\|container\|web\|logs,start,stop,restart\|running\|healthy$"
t "others: their logs only"            "1 list" "^target\|container\|locked\|logs\|"
t "the service is there"               "1 list" "^target\|service\|$U\|logs,start,stop,restart\|running\|"
t "container logs"                     "1 logs container web 50" "^log\|.*ERROR: no database"
[ -z "$(q '1 logs container web 50' | tr -d '\12\40-\176')" ] && echo "ok   no control characters" || { echo "FAIL control characters"; bad=1; }
t "service logs"                       "1 logs service $U 50" "hello from the test"
t "service logs need approval"         "1 logs service cron 50" "^error\|not allowed"
t "not approved: refused"              "1 prepare restart container locked" "^error\|not allowed"
t "protected, though in the list"      "1 prepare restart service ssh" "^error\|protected"
t "in the list but not there"          "1 prepare restart service gone" "^error\|missing"
t "a verb that isn't approved"         "1 prepare stop container broken" "^error\|not allowed"
for x in '1 list; id' '1 logs container $(id) 5' '1 logs container ../../etc 5' '1 logs container --help 5' '1 prepare rm container web' '1 do x restart container web' '2 list' '1 logs container * 5' '1 prepare restart container web extra' 'sh -c id' '1 list a b c d e'; do
  t "not a request: $x" "$x" "^error\|bad|^error\|not allowed"; done
t "without a yes: nothing"             "1 do 00000000000000000000000000000000 restart container web" "^error\|not confirmed"
K=$(q "1 prepare restart container web" | cut -d'|' -f2)
t "a yes for one thing isn't for another" "1 do $K stop container web" "^error\|not confirmed"
t "and it's used up"                   "1 do $K restart container web" "^error\|not confirmed"
K=$(q "1 prepare restart container web" | cut -d'|' -f2); touch -d '3 minutes ago' "$D/run/$K"
t "a yes from three minutes ago"       "1 do $K restart container web" "^error\|not confirmed"
grep -q first "$D/box/web" && echo "ok   after all that, web was never touched" || { echo "FAIL web was touched"; bad=1; }
rm "$D/etc/changes-on"
t "switch off: only logs offered"      "1 list" "^target\|container\|web\|logs\|"
t "switch off: refused"                "1 prepare restart container web" "^error\|changes off"
touch "$D/etc/changes-on"
( y "container restart, checked"       "restart container web" "^did\|yes\|running\|running\|healthy"
  y "container stop"                   "stop container web" "^did\|yes\|running\|exited"
  y "container start"                  "start container web" "^did\|yes\|exited\|running" ; exit $bad ) & a=$!
( y "service restart, a new start"     "restart service $U" "^did\|yes\|running\|running"
  y "service stop"                     "stop service $U" "^did\|yes\|running\|stopped"
  y "service start"                    "start service $U" "^did\|yes\|stopped\|running"; exit $bad ) & b=$!
wait $a || bad=1; wait $b || bad=1
( y "one that falls over isn't a success" "restart container broken" "^did\|no\|running\|exited"; exit $bad ) & a=$!
( y "nor one that comes back unhealthy"  "restart container sick" "^did\|no\|running\|running\|unhealthy"; exit $bad ) & b=$!
wait $a || bad=1; wait $b || bad=1
y "an app closes"                      "close app $APP" "^did\|yes\|running\|stopped"
[ $bad = 0 ] && echo "ALL OK" || echo "FAILED"; exit $bad
