#!/usr/bin/env bash
# Puts the JARVIS in this checkout on this server, without GitHub.   sudo ~/jarvis/deploy          build and install
#                                                                    sudo ~/jarvis/deploy --undo   the version before it
#                                                                    sudo ~/jarvis/deploy --check  only the checks, e.g. after a restart
# Changes only: /opt/jarvis/app, the "jarvis" command and service, the workflows that come with JARVIS (n8n/install-workflows.sh), JARVIS's GNOME extension, and GNOME's accessibility switch for you (how JARVIS reads buttons and text).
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
  [ ! -f "$1/jarvis.sh" ] || cp -a "$1/jarvis.sh" /usr/local/bin/jarvis
  [ ! -f "$1/jarvis.service" ] || { cp -a "$1/jarvis.service" /etc/systemd/system/jarvis.service; systemctl daemon-reload; }
  [ ! -d "$1/extension" ] || extension "$1/extension"
  [ -f $R/app/virtual-screen.js ] || as_user systemctl --user disable -q --now jarvis-screen 2>/dev/null || true   # a version from before it
  systemctl start jarvis; as_user systemctl --user restart jarvis-desktop || true; up; }

if [ "${1:-}" = --undo ]; then
  last=$(ls -1d $R/backup/*/ 2>/dev/null | tail -1); [ -n "$last" ] || die "there's no earlier version in $R/backup."
  back "${last%/}" || die "the earlier version doesn't answer: journalctl -u jarvis -n 30"
  echo "The version from before $(basename "$last") is back. Log out of Ubuntu and back in once."; exit 0
fi

CHECK=""; [ "${1:-}" != --check ] || { CHECK=1; shift; }
NEW=""; flows=""; noeyes=""; noagents=""
if [ -z "$CHECK" ]; then
# Several people or sessions may work on JARVIS at once: a checkout without what's on GitHub would take that off this server again.
if branch=$(as_user git -C "$HERE" rev-parse --abbrev-ref '@{upstream}' 2>/dev/null); then
  as_user git -C "$HERE" fetch -q 2>/dev/null || echo "GitHub can't be reached; comparing with what was fetched last."
  as_user git -C "$HERE" merge-base --is-ancestor "$branch" HEAD || die "this checkout lacks changes that are on GitHub ($branch): $(as_user git -C "$HERE" log --format=%h HEAD.."$branch" | tr '\n' ' '). Run git pull --rebase in $HERE first; nothing was changed."
fi

NEW=$(sudo -u "$WHO" mktemp -d); trap 'rm -rf "$NEW"' EXIT
echo "Building…"
sudo -u "$WHO" env DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 dotnet publish "$HERE/src/Jarvis.Server/Jarvis.Server.csproj" -c Release -o "$NEW/app" -v quiet --disable-build-servers > "$NEW/log" 2>&1 || { tail -20 "$NEW/log"; die "the build failed; nothing was changed."; }
# The agents for his other computers, which they download from here. Without them everything else still works.
echo "Building the agents for the other computers…"
mkdir "$NEW/agents"; chown "$WHO" "$NEW/agents"
sudo -u "$WHO" bash "$HERE/scripts/linux/agent/package.sh" "$NEW/agents" > "$NEW/ulog" 2>&1 & ubuntu=$!
sudo -u "$WHO" bash "$HERE/scripts/windows-agent/build.sh" "$NEW/agents" > "$NEW/wlog" 2>&1 & windows=$!
wait $ubuntu || { tail -5 "$NEW/ulog"; noagents="The Ubuntu agent's package was NOT made (see above)."; }
wait $windows || { tail -5 "$NEW/wlog"; noagents="$noagents The Windows agent's package was NOT made (see above)."; }
[ -s "$NEW/app/jarvis-server.dll" ] && [ -s "$NEW/app/ui-reader.js" ] && [ -s "$NEW/app/picture-window.js" ] || die "the build isn't complete; nothing was changed."

B=$R/backup/$(date +%Y%m%d-%H%M%S); install -d -m 700 $R/backup "$B"; chown root:root $R/backup
cp -a $R/app $R/config $R/data "$B/"; cp -a /usr/local/bin/jarvis "$B/jarvis.sh"; cp -a /etc/systemd/system/jarvis.service "$B/"; [ ! -d "$EXT" ] || cp -a "$EXT" "$B/extension"
echo "Saved the current version in $B."

bash "$HERE/scripts/linux/vision-model.sh" || noeyes="The vision model was NOT installed (see above): he can't look through the cameras until it is; everything else works."

bash "$HERE/scripts/linux/wake-model.sh" || echo "The wake word models were NOT installed (see above): \"Hey Jarvis\" in the room won't work until they are; everything else does."

# Live video in the app: GStreamer's H.264 encoder (x264), from Ubuntu's own packages, about 1 MB. Nothing else uses it.
[ -f /usr/lib/x86_64-linux-gnu/gstreamer-1.0/libgstx264.so ] && [ -x /usr/bin/gst-launch-1.0 ] || apt-get install -y -qq --no-install-recommends gstreamer1.0-tools gstreamer1.0-plugins-good gstreamer1.0-plugins-ugly >/dev/null || echo "The video encoder was NOT installed: live video in the app won't work until it is; everything else does."

bash "$HERE/scripts/linux/tv-library.sh" || echo "The TV's library was NOT installed (see above): he can't switch the TV until it is; everything else works."
# A TV that was paired from your account before this version: its pairing becomes JARVIS's own, and only his.
MINE=$(getent passwd "$WHO" | cut -d: -f6)/.local/share/jarvis-tv
if [ -f "$MINE/tv.json" ] && [ ! -e $R/data/tv ]; then
  install -d -m 700 -o jarvis -g jarvis $R/data/tv
  for f in tv.json cert.pem key.pem; do install -m 600 -o jarvis -g jarvis "$MINE/$f" $R/data/tv/; done
  rm -f "$MINE"/{tv.json,cert.pem,key.pem}; rmdir "$MINE" 2>/dev/null || true
  echo "The TV's pairing is JARVIS's now."
fi

[ ! -f /opt/n8n/compose.yml ] || bash "$HERE/scripts/linux/n8n/install-workflows.sh" || flows="The n8n workflows were NOT all installed (see above); everything else is."

install -d -m 755 $R/agents; for f in "$NEW"/agents/jarvis-agent-*; do [ ! -s "$f" ] || install -m 644 "$f" $R/agents/; done
# The program is root's: neither the service nor anything else running as jarvis can change what runs, also as you, on the desktop.
chown -R root:root "$NEW/app"; chmod -R go-w "$NEW/app"; rm -rf $R/app.new; cp -a "$NEW/app" $R/app.new
trap 'trap - ERR; echo "That went wrong halfway; putting the old version back." >&2; back "$B"' ERR
unit=$HERE/scripts/linux/jarvis-screen.service; screen=start
cmp -s "$unit" /etc/systemd/user/jarvis-screen.service && cmp -s "$NEW/app/virtual-screen.js" $R/app/virtual-screen.js || screen=restart
systemctl stop jarvis; rm -rf $R/app; mv $R/app.new $R/app; extension "$HERE/scripts/linux/gnome-extension/$UUID"
install -m 0755 "$HERE/scripts/linux/jarvis" /usr/local/bin/jarvis
install -m 0644 "$HERE/scripts/linux/jarvis.service" /etc/systemd/system/jarvis.service; systemctl daemon-reload
[ ! -d /usr/local/lib/jarvis-guard ] || install -m 755 "$HERE/scripts/linux/guard/watch.py" /usr/local/lib/jarvis-guard/watch.py
systemctl start jarvis
trap - ERR
if ! up; then
  journalctl -u jarvis -n 20 --no-pager || true
  back "$B" && die "the new version didn't start. The old one is back and running."
  die "neither version starts. The copy is in $B."
fi
# The screen for when no monitor is connected. Left alone when it's the same: the windows may be on it.
install -m 0644 "$unit" /etc/systemd/user/jarvis-screen.service; as_user systemctl --user daemon-reload || true
as_user systemctl --user enable -q jarvis-screen || echo "The virtual screen isn't set to start with your desktop."
[ "$(as_user systemctl --user is-active graphical-session.target)" != active ] || as_user systemctl --user $screen jarvis-screen || echo "The virtual screen didn't start: journalctl --user -u jarvis-screen -n 20"
as_user systemctl --user restart jarvis-desktop || echo "The desktop helper didn't restart; it starts at your next login."
as_user gsettings set org.gnome.desktop.interface toolkit-accessibility true || echo "Couldn't turn accessibility on: JARVIS may not see buttons in Firefox."
ls -1d $R/backup/*/ | head -n -3 | xargs -r rm -rf

echo "JARVIS is updated and running."
fi
[ "$(as_user gnome-extensions info $UUID 2>/dev/null | grep -oP 'Version: \K\d+')" = "$(grep -oP '"version": \K\d+' "$EXT/metadata.json")" ] || echo "Log out of Ubuntu and back in once (on the TV), so the new window control starts."
[ -z "$flows" ] || echo "$flows"
[ -z "$noeyes" ] || echo "$noeyes"
[ -z "$noagents" ] || echo "$noagents"

# One real request for each part. They aren't kept as his, and the reminder takes itself away again.
echo "Checking the live system…"; fails=0
ONLY=$*   # "sudo ~/jarvis/deploy weather prayer": after a small fix, only those checks
ask() { local r; [ -z "$ONLY" ] || grep -qiE -- "${ONLY// /|}" <<< "$1 $2 ${3:-}" || return 0; if r=$(timeout 90 /usr/local/bin/jarvis ask --check "$1" 2>&1) && grep -qiE -- "$2" <<< "$r"; then if grep -q "isn't connected yet" <<< "$r"; then echo "  wait  $1 (that account waits for you to connect it)"; else echo "  ok    $1"; fi; else echo "  FAIL  $1"; fails=$((fails+1)); fi; r=${r#JARVIS }; echo "        ${r:0:260}"; }
ask "check your automation system" "connected"
if [ -z "$flows" ] && [ -f /opt/n8n/compose.yml ]; then
  ask "what's the weather" "degrees"; ask "and tomorrow?" "tomorrow in kuwait" weather; ask "what's the news" "top news"; ask "convert 100 dollars to dinars" "dinar"; ask "when is the next prayer" "next prayer in .* is .* at .*, in [0-9]"
  ask "who was Ibn Battuta" "wikipedia"; ask "is github.com up" "is up"; ask "translate good morning to arabic" "صباح"; ask "what time is it in London" "london"; ask "شلون الجو بكرة" "بكرة" weather
  ask "research solid state batteries" "I read [0-9]+ source"; ask "how sure are you" "source" research
fi
ask "remind me tomorrow at 5 pm about the update check" "remind you"; ask "cancel the reminder about the update check" "cancelled"
# Everything made here is removed again by the next line; the last check looks for leftovers.
ask "add a task to finish the update check essay by Friday, high priority with subtasks zebra notes and zebra draft" "Added: .*high priority, 2 steps"; ask "what are my tasks" "update check"; ask "mark zebra notes as done" "1 step"; ask "delete the task finish the update check essay" "Off your list"
ask "every two hours check the server health" "every 2 hours.*only notify"; ask "show me all my active automations" "server health"; ask "pause it" "Paused: check the server health"; ask "delete it" "Deleted: check the server health"
ask "notify me if swap drops below 1 percent for 3 hours" "swap stays below 1 percent"; ask "delete it" "Deleted: alert for swap below 1"
ask "what's in my morning briefing" "weather"; ask "show me my notification settings" "Quiet hours|no quiet hours"; ask "check your server health" "processor"; ask "diagnose my server too" "processor"; ask "weekly briefing" "your week"
ask "what's unfinished" "unfinished|task|researched|talked"; ask "any important emails" "email|connected|Gmail"; ask "what assignments are due this week" "Canvas"
curl -s -m5 -X POST -H 'Content-Type: application/json' -d '{"auth":"not-a-phone-of-his-00","do":""}' http://127.0.0.1:47833/manage | grep -q "signed up" && echo "  ok    the management page refuses strangers" || { echo "  FAIL  the management page didn't refuse a stranger"; fails=$((fails+1)); }
curl -s -m10 http://127.0.0.1:47830/status | grep -q '"automations":{"active":' && echo "  ok    the dashboard has the automations" || { echo "  FAIL  the dashboard has no automations"; fails=$((fails+1)); }
# The first start after a new driver or Ollama compiles the vision model's program for the graphics card, once.
eyes() { curl -s -m5 http://127.0.0.1:47830/status | python3 -I -c 'import json,sys; v=json.load(sys.stdin)["vision"]; print("ok" if v["model_ready"] else v.get("problem") or "?")' 2>/dev/null; }
if [ -z "$ONLY" ] || grep -qiw camera <<< "$ONLY"; then
  for i in $(seq 150); do [ "$(eyes)" = "it's getting ready" ] || break; sleep 2; done
  if [ "$(eyes)" = ok ]; then echo "  ok    his eyes are ready"; else echo "  FAIL  his eyes aren't ready: $(eyes)"; fails=$((fails+1)); fi; journalctl -u jarvis -n 200 --no-pager -o cat | grep "Eyes" | tail -1 | sed 's/^/        /'
fi
# The room microphone, once one is chosen (jarvis mic use NAME).
if [ -z "$ONLY" ] || grep -qiw mic <<< "$ONLY"; then
  for _ in $(seq 15); do m=$(/usr/local/bin/jarvis mic 2>&1) && break; grep -q "none chosen" <<< "$m" && break; sleep 2; done
  if grep -q "none chosen" <<< "$m"; then echo "  wait  the room microphone: none chosen yet (jarvis mic use NAME)"; elif grep -q "^Microphone:.*: on" <<< "$m" && ! grep -q "isn't working" <<< "$m"; then echo "  ok    the room microphone"; else echo "  FAIL  the room microphone"; fails=$((fails+1)); fi; sed 's/^/        /' <<< "$m"
fi
# The cameras: "sudo ~/jarvis/deploy camera" does only these, and also takes the desk camera off the USB bus and brings it back, as pulling its plug would.
ask "are the cameras connected" "is connected" camera; ask "what do you see through the desk camera" "[a-z]{3}" camera; ask "can you see me" "see" camera; ask "switch cameras" "using" camera
# Said in other words, several steps, and after a look: by the cameras, never the desktop or the conversation.
ask "Looking at the desk what do you see" "[a-z]{3}" camera; ask "what about now" "[a-z]{3}" camera; ask "what changed" "change since|gone|now|any more" camera; ask "switch back, switch cameras and look at me again" "see (you|anyone)|only see" camera
if grep -qiw camera <<< "$ONLY"; then
  for d in /sys/bus/usb/devices/*; do
    [ "$(cat "$d/idVendor" 2>/dev/null):$(cat "$d/idProduct" 2>/dev/null)" = 045e:0811 ] || continue
    trap 'echo 1 > "$d/authorized"; [ -z "$NEW" ] || rm -rf "$NEW"' EXIT; echo 0 > "$d/authorized"; sleep 1
    r=$(timeout 60 /usr/local/bin/jarvis ask --check "look at my desk" 2>&1) || true
    if grep -q "can't look.*isn't connected" <<< "$r"; then echo "  ok    unplugged, he says so"; else echo "  FAIL  unplugged"; fails=$((fails+1)); fi; echo "        ${r:0:200}"
    echo 1 > "$d/authorized"; sleep 3; trap '[ -z "$NEW" ] || rm -rf "$NEW"' EXIT
    ask "is the desk camera connected" "Microsoft camera, on your desk, is connected" "camera, plugged in again"; ask "what is on my desk" "(you|there|see|desk|carpet|rug)" "camera, plugged in again"
    break
  done
fi
ask "morning briefing" "servers"; ask "is any maintenance needed" "server"; ask "how is the server doing" "processor"
python3 -I - $R/data <<'P' || { echo "  FAIL  something from these checks is still there"; fails=$((fails+1)); }
import json, os, sys
def edit(name, change):
    f = os.path.join(sys.argv[1], name)
    if os.path.exists(f):
        return change(json.load(open(f)))
left = edit('agenda.json', lambda a: [i for i in a['Items'] if 'update check' in i['Text'] or i['Text'] == 'check the server health' or (i.get('Rule') or {}).get('Value') == 1]) or []
left += edit('tasks.json', lambda a: [i for i in a['Items'] if 'update check' in i['Title'].lower() and not i.get('Done')]) or []
sys.exit(1 if left else 0)
P
if [ -f $R/n8n.key ] && [ -d /var/lib/docker/volumes/n8n_data/_data ]; then
  if grep -rqFf <(tr -d '[:space:]' < $R/n8n.key; echo) /var/lib/docker/volumes/n8n_data/_data; then echo "  FAIL  JARVIS's key is in plain text in n8n's data"; fails=$((fails+1)); else echo "  ok    JARVIS's key is nowhere in n8n's data"; fi
fi
[ $fails = 0 ] && echo "ALL CHECKS PASSED." || echo "$fails CHECK(S) FAILED; the others passed."
echo "To go back:  sudo ~/jarvis/deploy --undo"
if ! command -v tesseract >/dev/null; then
  a=""; { true < /dev/tty; } 2>/dev/null && read -r -p "Also install Tesseract (about 5 MB, from Ubuntu), so JARVIS can read windows that don't describe themselves? [y/N] " a < /dev/tty || true
  [[ ! $a =~ ^[Yy] ]] || apt-get install -y -qq tesseract-ocr >/dev/null || echo "Tesseract didn't install; everything else works without it."
fi
