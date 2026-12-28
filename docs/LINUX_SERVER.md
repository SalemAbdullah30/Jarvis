# JARVIS on the home server (Linux)

The home server runs JARVIS's **brain, ears and voice around the clock**: the model (qwen3:8b in Ollama),
speech-to-text (whisper.cpp) and the Kokoro "Fable" voice. The JARVIS on your gaming PC keeps doing what only it can
do there: windows, apps, Brave, the HUD.

```
 room mic ─► [ home server: voice detector ─► whisper ─► "said to me?" ─► brain ] ─► room speaker
                         ▲                                                 │
   iPhone app ───────────┘                     things to do on the PC ─────┴──► JARVIS on the PC (signed)
   JARVIS on the PC ──► its model and speech-to-text run here (signed)        Wake-on-LAN ──► PC
```

## Install (one command)

On the server (Ubuntu 24.04 or newer, x86-64), over SSH or at its keyboard:

```bash
curl -fsSL https://raw.githubusercontent.com/SalemAbdullah30/Jarvis/main/scripts/install-linux.sh | sudo bash
```

Until the server is merged into `main`, install from its branch:

```bash
curl -fsSL https://raw.githubusercontent.com/SalemAbdullah30/Jarvis/linux-server/scripts/install-linux.sh | sudo bash -s -- linux-server
```

It takes 5–15 minutes the first time (it builds whisper.cpp for your CPU and downloads about 650 MB of voice and
speech models, each checked against a known SHA-256). Running it again adds only what's missing and updates JARVIS;
`jarvis update` does the same later. It **never downloads an AI model without asking**, and never changes
`/opt/jarvis/config/server.json` once it exists.

What must already be there: Ubuntu with `sudo`, internet, and **Ollama** on `127.0.0.1:11434` with `qwen3:8b` (the
installer offers `ollama pull qwen3:8b` if it's missing). Ollama in Docker works if it's published on 127.0.0.1:11434.

### A small server of its own (home server 2)

From a checkout of the project, this installs Ollama with a small model, light settings, and then JARVIS as above:

```bash
sudo bash ~/jarvis/scripts/linux/setup-standalone.sh
```

The room mic starts off, so no speech-to-text process runs until there's a microphone. To grow later, change
`/opt/jarvis/config/server.json` and run `jarvis restart`:

| When | Change |
| --- | --- |
| A microphone is connected | nothing in this file: `jarvis mic use NAME` ("The room microphone and the wake word", below) |
| 16 GB RAM and a 6 GB card | the NVIDIA driver, then `ollama pull qwen3:4b` and `model.name` to `"qwen3:4b"` |
| More than that | `model.name` `"qwen3:8b"`, `context_tokens` 8192, `keep_warm_minutes` 60 (the normal settings) |

## Dashboard and memory

`http://SERVER:47830/` shows how JARVIS and the server are doing (read-only, his Tailscale devices only, no words heard or said).

"Remember that …", "what do you remember (about …)?", "forget number 2", "correct number 2 to …" and "forget …" are kept in `/opt/jarvis/data/memory.json`. Moving to
new hardware: copy `/opt/jarvis/data` and `/opt/jarvis/config/server.json`.

## Then, once

| Step | Command |
| --- | --- |
| See how everything is | `jarvis status` |
| Test the speaker | `jarvis say "Good evening, sir."` |
| Pick the mic and speaker | `arecord -l` and `aplay -l` list them; put e.g. `"microphone": "plughw:1,0"` in `/opt/jarvis/config/server.json`, then `jarvis restart` |
| Link to JARVIS on the PC | On the PC: HUD > Voice & mic > Phone, turn it on, **Pair a phone**. On the server: `jarvis pair-pc 192.168.1.20 123456` (the PC's address and code) |
| "Jarvis, turn on my PC" | Put the PC's wired network card address in `pc.mac` (Windows: `ipconfig /all`, "Physical Address"), and turn Wake-on-LAN on in the PC's BIOS and network card settings |
| Your voice only | `jarvis enroll` (three 6-second recordings). After this, guests and the TV can't give orders |
| The PC uses the server as its brain | Server: `jarvis pair`. PC, in the Jarvis folder: `powershell -ExecutionPolicy Bypass -File scripts\pair-server.ps1 -Server 192.168.1.50 -Code 123456`, then restart JARVIS |
| The iPhone app talks to the server | Server: `jarvis pair`. In the app, enter the address it shows and the code. Through Tailscale that's the server's **name** (`jarvis:47830`), not its 100.x address: iOS blocks plain HTTP to 100.x, and the app then says it can't reach JARVIS |

## Talking to him in the room

With `"mode": "addressed"` there's **no wake word** (with one: the next section). He answers:

- anything with "Jarvis" in it, at the start or the end ("turn on my PC, Jarvis");
- requests said to him: "Can you open Steam on my second monitor?", "Turn on my PC.", "Is my PC on?",
  "How's the server doing?", "What time is it?";
- follow-ups while you're talking with him (20 seconds after each answer).

He stays silent for talk between people ("Do you want some tea?", "We had a lovely dinner") and goes quiet again
right after doing something, so your conversation carries on. Things to do on the PC go to the JARVIS there; if the PC
is off he asks "Shall I turn it on?", wakes it, and does it once it's up. "Stand by" or "that's all" ends a
conversation; "stop" stops him talking.

Stricter: `"mode": "name"` (only sentences with "Jarvis"). Muted: `jarvis mute` closes the room mic until
`jarvis unmute`.

## A camera live in the app

"Show me my desk live", "stream the desk camera", "I want to see my desk, not a picture": the app opens a moving view above the conversation, which goes on. It stays until he closes it or says "stop", "close it", "that's enough".
"Switch camera" and "now show me my face" turn it to the other one in the same view; "full screen" and the buttons do what they say. "On the TV" shows it there instead (a few pictures a second, ten minutes at most), and so does asking in the room while the app isn't open.

- **Three different things** (`VideoTalk`, `PictureTalk`, `VisionTalk`): something that moves is live video; a photo or picture is one picture; a question about what's there is looked at and answered. A question during the video uses the same stream.
- **How:** the camera's JPEGs become H.264 on the processor (x264 through GStreamer, 1280x720, 30 a second, 2.5 Mbit/s, about one core) and go down one signed connection. Measured on the server: about 80 ms from the camera to the network.
  When the connection can't keep up, pictures are left out up to the next whole one (one a second) and it steps down to 540p and 360p; after 20 quiet seconds it tries the better one again. No WebRTC: Tailscale already finds the way and encrypts, and it would need a large foreign library in the app.
- **Private:** Tailscale only, only for a paired phone, never recorded. The camera is let go when the last one stops watching; a phone that vanished is noticed within 12 seconds. The app lets go when it leaves the screen, and goes on when it's back.

For the app: it sends `X-Jarvis-Can: video` with every request. `GET /phone/state` then has `video`: null, or `{"n": 1798360000000, "camera": "here:desk", "role": "desk", "name": "Microsoft"}`: open that camera, once for each `n`.
`POST /phone/video` with `{"camera": "here:desk"}` answers 200 and goes on sending until either side ends it. Each message has a head of 13 bytes (high byte first): what it is (1 byte), its length (4), when it was taken (8, milliseconds since 1970).
0 is JSON: `camera`, `role`, `name`, `height` and `full` (true, false or null: leave it) before the first picture and after each change; `{"problem": "…"}` while there's no picture; `{"closed": true}` at the end. 1 is an H.264 picture that stands on its own (Annex B), 2 one that changes the one before.

## The TV, and which computer is on it

`jarvis tv pair` once: the TV shows a code, you type it. From then on JARVIS is one of its remotes (Android TV Remote protocol v2, the library androidtvremote2). No ADB, no developer options.

- **Say:** "Switch to Server 1", "switch back to Jarvis", "HDMI 2", "turn the TV off", "TV volume 30", "mute the TV", "open Netflix on the TV", "press home on the TV" and then just "down", "OK", "what's on the TV?".
  Without "TV", volume and YouTube are the computer's, as before.
- **Done means the TV reported it:** on or off, volume, muted, the app in front. It does **not** report which HDMI input is showing, only that its inputs are open, so after a switch he asks "Does the TV say HDMI 2?".
  Say no, and your orders stay with the computer you were on; say "that's HDMI 3" and he remembers it. Arrows and OK aren't reported either; he says "sent".
- **Which input is which** is learned, never assumed: "learn the TV inputs", or `jarvis tv learn`. He opens the TV's inputs one by one and you say the number it shows. The maker's own numbers aren't the sockets' numbers, and the TV doesn't tell.
  Each input is opened by its own link, not by stepping through a menu, so asking twice or coming from Home can't end on the next one. Until an input is learned he says so and switches nothing.
  Which computer is in which socket is separate: "Server 1 is on HDMI 3", or `jarvis tv plugged server1 3`.
- **The computer you're on** is who your orders are for. With Server 1 on the TV nothing is opened, closed or typed on Server 2 unseen (`DesktopLink.Blocked`); "open Firefox on Server 2" does it there anyway. Conversation, memory,
  the microphone and the cameras don't change with it. He can't control Server 1 itself: `scripts/linux/agent` is ready for that and isn't installed.
- **His voice** goes over HDMI 1, so it isn't heard while the TV shows something else. With a speaker on Server 2: `jarvis tv sound NAME`; the desktop's output then moves there and back by itself. The iPhone app always answers on the phone.
- **Known limit:** what the TV plays from another input doesn't pass through this PC, so the echo canceller can't take it out. Speech in a film can count as a follow-up for 45 seconds after the last word, and "Hey Jarvis" in it wakes him.
  `jarvis enroll` keeps other voices from giving orders.
- **Another address:** he finds the TV again by the Bluetooth address it announces, and only talks to the certificate it was paired with. A lost connection comes back by itself (1 to 30 seconds).
- `jarvis tv` shows how it is; the other forms are in `jarvis help`. Pairing, inputs and the chosen computer: `/opt/jarvis/data/tv`, only for the service. `scripts/linux/tv-library.sh` fetches the library, checked by SHA-256.
- Found on this TV (Changhong/MediaTek, Android 11): it ignores the keys `TV_INPUT_HDMI_1`, `_2` and `TV_INPUT`. A link to MediaTek's own input does it (`HW4`, `HW5` and so on; he read HDMI 2 on the TV for `HW5` and HDMI 3 for `HW6`). After the Home key Android holds back anything
  opened for 5 seconds, so he steps through the TV's settings instead. `market://launch` links are refused and end the connection, so apps open by their web address: YouTube, Netflix and Prime Video.

For the app, signed like the rest and through Tailscale: `GET /phone/tv` gives how it is; `POST /phone/tv` with `{"what": …, "value": "…"}` does one thing and gives the same back, with `say` (for him) and `ok`. `what` and its values, always as text:
`input` 1, 2, 3, server1, server2; `seen` yes, no (after `input`: does the TV show that number); `learn` empty to start, then 1 to 4 or none for each input while `learning` is true; `plugged` "server1 3"; `power` on, off; `volume` up, down, 0 to 100; `mute` on, off; `app` one of `apps`; `key` home, back, up, down, left, right, ok, settings;
`sound` a speaker's name or none; `pair` an address or empty, then `code`. A switch takes 2 to 9 seconds.

```json
{"say": null, "ok": null, "paired": true, "name": "Family Room TV", "connected": true, "problem": null, "on": true, "front": "HDMI 1, Server 2", "volume": 27, "volume_max": 100, "muted": false,
 "active": "server2", "active_name": "Server 2", "confirmed": true, "controls_active": true, "heard": true, "away_sound": "",
 "inputs": [{"port": 1, "computer": "server2", "name": "Server 2", "seen": true, "known": true}], "learning": false, "apps": ["YouTube", "Netflix", "Prime Video"]}
```

`front` is null when it's off or doesn't say; `heard` is whether his voice can be heard in the room, null when that isn't known; `confirmed` is false until he has said that he sees the computer.

## The room microphone and the wake word

`jarvis mic use L80` once: from then on, also after a restart, he waits for **"Hey Jarvis"**. A short tone means he's listening. Say the request in the same breath or after the tone, and go
on talking without the wake word: he listens until 45 seconds after the last word (yours or his), or until "that's all". Talk over him and he stops; "Hey Jarvis" always stops him.

- `jarvis mic` shows the microphone, the output, and whether all of it works. `jarvis mic output tv` or `l80`, `volume 0-100`, `mode wake | addressed | name | off`, `sensitivity low | normal | high`,
  `conversation 10-180` (seconds), `interrupt on | off`. The same on the dashboard (this browser has to be paired once). Kept in `/opt/jarvis/data/room.json`, which goes before `server.json`.
- **Which microphone:** by maker, model and serial number (PipeWire's name, `usb-Jieli_Technology_L80_00006F64096B22E7-00`), never by a card number. Unplugged, he looks for it every 2 seconds, and
  never takes another one instead.
- **Output:** the Ubuntu desktop's own ("play the sound on the TV" changes the same thing), at its volume. PipeWire remembers it.
- **Others can wake him** until you run `jarvis enroll` once with this microphone. After that only your voice gives orders.
- How: the microphone and speakers belong to the signed-in desktop, so the desktop helper passes the sound to the service on 127.0.0.1:47834 with its key (`SoundDoor.cs`). PipeWire's WebRTC canceller takes
  out whatever plays on the output in use, and noise. The wake word model (`OnnxRuntime.cs`, 1.6 % of one core) listens to the sound as it came in and to the cleaned one, everything else to the cleaned
  one. Whisper only runs after the wake word. Nothing here uses the graphics card, and no sound is kept. The desktop has to be signed in (it does that by itself after a restart); before that he speaks through ALSA.
- openWakeWord's trained models are for non-commercial use (CC BY-NC-SA 4.0). `scripts/linux/wake-model.sh` fetches them, checked by SHA-256; they aren't in Git.

For the app, signed like the rest and through Tailscale: `GET /phone/audio` gives how it is; `POST /phone/audio` with `{"what": …, "value": "…"}` changes one thing and gives the same back, with `problem_change`
(a sentence for him) when it couldn't be done, else null. `what` and its values, always as text: `mode` wake, addressed, name, off; `microphone` an `id` from `microphones`; `output` a `name` from `outputs`; `volume` 0 to 100;
`sensitivity` low, normal, high; `conversation` 10 to 180; `interrupt` on, off. A change takes up to 5 seconds. Errors are as everywhere: 401 not signed, 403 not through Tailscale.

```json
{"mode":"wake","microphone":"L80","hearing":true,"problem":null,"echo_cancelled":true,"wake_ready":true,"wake_problem":null,"level":0.004,"conversation":false,"last_wake":"2026-12-27T00:22:11",
 "desktop":true,"microphone_id":"usb-…-00","microphones":[{"id":"usb-…-00","name":"L80","webcam":false}],"outputs":[{"name":"the TV","current":true}],"volume":85,
 "sensitivity":"normal","conversation_seconds":45,"interrupt":true,"voice_only":false}
```

`/status` has the first eleven under `room`, for everyone at home. `desktop` false: nobody is signed in to Ubuntu, and the lists are empty.

## Controlling the Ubuntu desktop (the TV)

JARVIS controls the desktop he runs on. Say it to the room mic or the phone:

| You say | He does |
| --- | --- |
| "Open Firefox", "open Jellyfin", "launch the terminal" | opens it and brings it to the front |
| "Switch to Jellyfin", "go back to Firefox" | brings it to the front (opens it if it isn't) |
| "Move it to the left", "put VS Code on the right 70 percent", "make the browser smaller", "top left", "on the second screen" | moves and sizes the window |
| "Put Firefox and Files side by side", "Firefox and VS Code 70 30", "arrange my windows in a grid" | arranges two to six windows |
| "Minimize both", "bring them back", "undo that" | the windows of the last order, together |
| "Put everything back the way it was" | every window as it was before the first order; asks before closing what he opened |
| "Save this layout as programming", "prepare my programming workspace" | keeps a layout (over restarts), opens what's missing and puts it in place |
| "Go to workspace 2", "move it to the next workspace" | workspaces |
| "Click Save", "click 7 in the calculator", "right click …", "drag trip plan to old" | the thing with that name, wherever it is now |
| "What's on my screen?", "what does this page say about …?" | reads the window in front |
| "Go to example.com", "search for …", "new tab", "switch to the … tab", "go back a page" | the browser |
| "Copy that", "paste", "what's on my clipboard?" | the clipboard |
| "Find the file trip plan", "create a folder called …", "move … to …", "delete …" | files in your home folder; deleting asks first and only uses the trash |
| "Stop" | the emergency stop: ends what's under way, a running command and a held mouse button too (phone: the stop button) |
| "Close this", "close Firefox" | closes the window in front, or that app |
| "Make it full screen", "exit full screen", "minimize it", "maximize it" | the window in front, or the one you name |
| "Pause", "play", "next episode", "previous" | whatever is playing (Jellyfin, Firefox…) |
| "Volume up", "turn it down", "volume to 30", "mute", "unmute" | the TV's sound |
| "Type hello", "press F11", "press ctrl plus t", "scroll down" | into the window in front |
| "What's open?", "take a screenshot" | tells you; saves to Pictures/Screenshots |
| "How are my containers?", "is WCS running?" | checks Docker and tells you |
| "Restart the WCS web container", "how much space is left?" | asks "Shall I run: …?" and runs it only after your yes |

Several orders in one sentence work ("open VS Code and put it on the right"), and so do common orders in Arabic
("افتح الملفات وحطها على اليمين"); his answers are in English. Other wording goes to the model, which may only choose from a
fixed list of steps and from the apps you named; it can't close anything without your yes.

He checks the desktop after every order and says so when something didn't happen or when he can't tell. Names that
could do damage or send something ("Delete", "Pay", "Send"…) are clicked only after your yes. While the screen is
locked, windows, clicks, typing and reading don't work, and he doesn't unlock it. What's on the screen and the clipboard isn't logged or kept.

**Reading the screen** uses GNOME's accessibility information; the installer turns that switch on (Firefox and others show
their buttons only with it, from their next start). Windows that don't describe themselves are read from a picture with
Tesseract if it's installed (`sudo apt install tesseract-ocr`, English); the picture is deleted right after.

**Trying this checkout without GitHub:** `sudo bash scripts/linux/deploy.sh` backs up, installs, and puts the old version back if
the new one doesn't start; `sudo bash scripts/linux/deploy.sh --undo` goes back later. Other computers: `docs/DEVICE_AGENTS.md`.

**Without a monitor** the desktop goes on, on a virtual 1920x1080 screen: docs/DEVICE_AGENTS.md, "Without a monitor".

How it works: GNOME on Wayland lets only its own extensions control windows, so the installer adds a small GNOME
extension (JARVIS desktop control) and a helper that runs as you when you log in (`jarvis-desktop`, a user service).
**After installing or updating, log out of Ubuntu and back in once**; `jarvis status` then shows `Desktop: ready`.
The JARVIS service talks to the helper on 127.0.0.1 only, with a key only the two of them can read. Commands run as
you, never with sudo, and only the exact command you said yes to.

## Pictures, live vision and everyday orders

| You say | What happens |
|---|---|
| "Take a photo of my desk and show it to me on the TV" | a new picture, full screen; "close the pictures" or Esc goes back to what was there |
| "Show both cameras side by side" | moving pictures, ten minutes at most |
| "Send my screen to my phone" | in the conversation of the iPhone app 2.0; asked anywhere else they go to the TV, and he says so |
| "Keep looking at me", "watch my desk", "stop looking" | live vision, `vision.live_minutes` (10) after you last asked about it |
| "Did you see what I just did?", "what changed?" | while live vision is on: the last movement, with when it was |
| "Find the PDF I downloaded yesterday", "open it", "put it in that folder" | files in your home folder; when several fit he asks which |
| "Open Firefox, go to YouTube, open my home folder and put both windows side by side" | one step after the other; "continue" does what a stop left |
| "Play the first video", "close the YouTube tab", "what tabs are open?" | read from the page itself, not from a picture |
| "Switch the sound to the TV", "open the wifi settings", "lock the screen" | checked afterwards; after a lock you need your password |

"Desktop" in a sentence about a photo or a camera means your desk; a screenshot means the computer's screen.
For the app: `/phone/ask` with `"pictures": true` says it can show them; `last.pictures` in `/phone/state` then lists `{id, source, caption, taken}`, and `POST /phone/picture {id}` gives the
picture. `POST /phone/live {"on": true, "cameras": ["user", "desk"]}` switches live vision; `live` and `live_until` are in the state. Pictures and live vision are Tailscale only.
`last.steps` in the state lists `{asked, status, say}` (`done`, `failed`, `asked`: waits for your answer, `left`: not started), and `doing` is `{step, of, what}` while he works on that phone's request, else null.
`GET /phone/tools` is the list of what he can do (`ToolBook.cs`): what each tool needs, whether it asks first, and how it's checked. The planner may use only those marked `free`.

## Cameras

Two webcams on the server, each with a job. They're known by USB maker and model, so another port, a replug or a restart changes nothing:

| Role | Camera | USB | For |
| --- | --- | --- | --- |
| `user` | Logitech BRIO 4K | 046d:086b | looks at you |
| `desk` | Microsoft LifeCam Studio | 045e:0811 | your desk, things, text |

| You say | He does |
| --- | --- |
| "Look at me", "can you see me?" | one picture with the Logitech |
| "What's on my desk?", "look at my desk" | one picture with the Microsoft |
| "What am I holding?" | the Logitech, then the Microsoft if there's nothing in your hand |
| "Can you read this?" | the Microsoft at full size, then the Logitech |
| "What colour is it?", "look again", "what about now?" | a new picture each time, after an answer |
| "What changed?", "am I still doing that?", "is it still there?" | a new picture, checked against the last one of that camera (up to ten minutes) |
| "What was I holding before?", "when did you last see me?" | no picture: what he remembers seeing, with the time |
| "Switch cameras", "switch back", "use the desk camera" | that one for the next ten minutes |
| "Switch cameras and look at me", "look at me, then at my desk" | each step in order; "me" and "my desk" always get their own camera |
| "… on my PC" | the cameras of the main PC, once linked |
| "Remember what's on my desk" | keeps the words, not the picture |
| "Are the cameras connected?" | says which are |

- **In your own words,** English or Arabic: the request is read by what it's about, not by set sentences. What only might be about the room ("is this tie straight?") gets a
  yes or no from the vision model first, without a picture. Code: `src/Jarvis.Core/Vision/VisionTalk.Understand.cs`, `VisionArabic.cs`.
- **Only when you ask.** A picture is looked at by a model on this server and never written to disk. The last one of each camera stays in memory for ten minutes, for
  "what changed?"; a restart or "forget our conversations" drops it sooner. The camera closes four seconds later. What was read from a paper isn't logged either.
- **Always a new picture.** The driver stamps each frame with the time; one from before the question, or the same one twice, is refused.
- **Now and before are kept apart.** What was seen goes to `data/seen.jsonl` (words only, 30 days) and not into the conversation, where the language model repeated it as if it
  were now. If the language model claims to see something, JARVIS looks instead.
- **Why did he say that?** `journalctl -u jarvis | grep -E "Intent|Looked"`: how the request was understood, the camera, when it was asked, when the frame was taken, how old it was, and how long the model took.
- **No picture, no answer.** Unplugged, in use by another program, a covered lens or a broken picture: he says so.
- **The graphics card:** the vision model (`qwen3-vl:2b-instruct`, about 2.7 GB with a picture) fits beside `qwen3:1.7b` on a 6 GB card, so talking goes on as before.
  It starts when you ask, in about a second, and closes 45 seconds after the last question (`vision.keep_seconds`). JARVIS runs it himself with the `llama-server`
  that comes with Ollama, because Ollama gives every picture at least 1,024 tokens: 9 seconds a look instead of 2.5. Reading text uses that detail, and takes about 8.
  `scripts/linux/vision-model.sh` installs it; the deployment runs that.
- **After a new NVIDIA driver or Ollama** his eyes take a minute or two to get ready, once; he says so if you ask. `journalctl -u jarvis | grep Eyes` shows it.
- **What it can't do well:** small or blurred things get the wrong name (a car key was "a remote control"). "Can you see me?" first asks which parts of a person are
  there, because a small model asked what you're wearing dresses an empty room.
- **Dashboard:** `http://jarvis:47830/` shows whether they're connected. A preview needs that browser paired once (`jarvis pair`) and works over Tailscale or on the
  server itself, never over plain Wi-Fi. It stops after a minute.
- `jarvis cameras` lists what's plugged in and what it can do; `jarvis cameras test` takes a picture with each. Settings: `vision` in `server.json`.
- Checks on the live system: `sudo ~/jarvis/deploy camera`, which also takes the desk camera off the USB bus and brings it back.

### The main PC's webcams

A small program on the PC (`src/Jarvis.Camera`) calls the server over Tailscale and waits; it takes a picture only when the server asks. It opens no port, runs
without administrator rights, starts at Windows login, and connects again by itself. To the brain they're cameras like the others.

1. On the server: `~/jarvis/scripts/windows-camera/build.sh` makes `dist/jarvis-camera-windows.zip`. Send it: `sudo tailscale file cp ~/jarvis/dist/jarvis-camera-windows.zip PC-NAME:`
2. On the PC, with Tailscale on: unpack it and double-click **Install JARVIS Camera.cmd**. It asks which camera looks at you and which at your desk.
3. On the server: `jarvis pair`, and type the code on the PC. It then takes a test picture with each camera.
4. Ask: "can you see me on my PC?"

If it doesn't work: `%LOCALAPPDATA%\JARVIS\Camera\camera.log`; Windows Settings > Privacy & security > Camera > "Let desktop apps access your camera".
Remove: `powershell -ExecutionPolicy Bypass -File Install-JarvisCamera.ps1 -Uninstall`, and on the server `jarvis devices`, `jarvis forget ID`.

## The iPhone app (2.1)

On top of 2.0, signed and through Tailscale only like the rest (`src/Jarvis.Server/PhoneMore.cs`). GET gives, POST changes; an answer with `ok` false has the reason in `say`.

| Path | What |
|---|---|
| `/phone/accounts` | accounts and the state of Canvas; `what`: client, begin, finish, canvas, sync, feed, rename, notify, disconnect |
| `/phone/mail` | `what`: list, read, summary, unread_summary, reply; draft, send (needs `confirmed`) |
| `/phone/calendar`, `/phone/event` | everything between two days; a new event in the calendar he chose |
| `/phone/notices`, `/phone/push` | the notice centre; the app's address at Apple |
| `/phone/session` | new, continue, rename, delete a conversation |
| `/phone/computers`, `/phone/desktop`, `/phone/screen`, `/phone/touch`, `/phone/home` | his computers and lights: [DEVICE_AGENTS.md](DEVICE_AGENTS.md), "For the app" |
| `/phone/chart`, `/phone/limits` | measurements of a week; when he's warned (`data/limits.json`, `config/watch.json` stays as it is) |
| `/phone/seen`, `/phone/document` | what he noted of what he saw; a question about a document |

- **Email and documents are read by the local model without any tools**, so nothing written in them can make him do something.
- **Canvas:** the feed is read every half hour. A valid one without assignments says "Canvas connected successfully. No upcoming assignments."; a link that never worked, one that stopped working, no connection and a fault of Canvas are told apart, and only the first isn't kept.
- **Touch control** works on every computer with an agent, never while it's locked. Folders: his home without hidden files, programs aren't started.
- **Two TVs:** `data/tv` (Android TV) and `data/tv-vizio` (VIZIO OS). The one that answers is used. The VIZIO TV reports its input, so it's shown as checked; the Android TV doesn't, so he's asked.

## The iPhone app (2.0)

`ios/README.md` is about the app. On the server, `PhoneApi.cs` answers its screens with what the rest of JARVIS already keeps or measures. Every request is signed by a
paired phone (`PhoneAuth`), as before, and all but `/phone/state`, `/phone/ask`, `/phone/stop` and `/phone/about` are answered through Tailscale only, like the cameras.

| Path | What |
| --- | --- |
| `GET /phone/about` | version, the server's clock, where he can be heard and why not |
| `GET /phone/cameras`, `POST /phone/camera`, `/phone/look` | the cameras, one picture, a question about a new picture or about one sent along. Nothing is kept |
| `GET /phone/devices`, `POST /phone/device` | the machines, and one of them measured now |
| `GET`, `POST /phone/alerts` | incidents and what was sent; mute, test |
| `POST /phone/day` | one part of the day: agenda, weather, prayer, news, calendar, email, assignments, briefing |
| `GET`, `POST /phone/manage` | scheduled tasks, alerts, tasks, memory, notification settings, briefing sections |
| `GET`, `POST /phone/workflows` | the approved n8n workflows: run one, or turn one off (`data/workflows-off.json`; `automations.json` stays as written) |
| `POST /phone/history`, `/phone/speech` | past conversations, his voice as a WAV |

Restarting or stopping a container goes through `/phone/ask` in words, so the rules, the question and the check afterwards are the ones he always uses.

## Private by design

- Audio lives in memory for one sentence and is never written to disk. Sentences that weren't for him are dropped
  and their words aren't logged.
- What he did is in `/opt/jarvis/data/audit-YYYY-MM.log` (readable by the jarvis account only).
- The door (port 47830) answers his Tailscale devices only; the home network too with `"allow_home_network": true`, or when there's no Tailscale. Firewall, SSH and the security watch: `docs/SECURITY.md`. Every device pairs
  with a 6-digit code that lasts 3 minutes; every request after that is signed, can't be replayed, and a changed body
  fails. Ollama and whisper listen on 127.0.0.1 only; the PC can use them through the door, but never to download,
  create or delete a model.
- `GET /status` (for the TV dashboard) shows health only: CPU, memory, disk, temperatures, whether the PC is on. No
  words heard or said.

## When something doesn't work

| What you see | What to do |
| --- | --- |
| `jarvis status` says JARVIS isn't running | `journalctl -u jarvis -n 50` says why |
| "L80: it isn't plugged in" | Plug it in; he finds it within 2 seconds. `jarvis mic` shows what PipeWire sees |
| He speaks, but nothing is heard | `jarvis mic`: another output or a low volume? `jarvis mic output tv`, `jarvis mic volume 85` |
| "Room mic: … cannot find card" | Wrong `microphone`: `arecord -l`, then e.g. `plughw:1,0` |
| He hears himself | Use a headset-style mic or move the speaker away; he ignores the mic while he talks |
| "Ollama isn't answering" | `curl 127.0.0.1:11434/api/tags`; start Ollama or publish its Docker port on 127.0.0.1 |
| The PC doesn't wake | Wake-on-LAN off in BIOS or the network card's Power Management, or the PC is on Wi-Fi |
| Pairing refused | Codes last 3 minutes and one device: `jarvis pair` again |

Remove: `sudo systemctl disable --now jarvis && sudo rm -rf /opt/jarvis /etc/systemd/system/jarvis.service /usr/local/bin/jarvis && sudo userdel jarvis`.

## His other machines

"How is Server One doing?", "what is its temperature?", "what's using the most RAM?", "compare it with your own server", "how are both servers?", "is WCS up?".

```
request (phone, typed, room) → DeviceTalk (which machine, what about it; remembers the last question 10 minutes)
   → DeviceMonitor, measured now, nothing cached:
       this machine   /proc, /sys, cgroups
       another one    its Netdata over Tailscale: HTTPS, reads only; the certificate and Netdata's machine id must both match
                      + a fixed report over SSH (optional): graphics card, containers' names and health, failed services
                      + its services' pages: up means it answers without a server error
   → DeviceSpeech: sentences made from the numbers by rule. The model is never asked, so it can't make any up.
```

- **The list** is `/opt/jarvis/config/devices.json` (example: `config/devices.example.json`). A new machine is a new entry. `jarvis servers` prints everything measured now.
  A machine with Netdata, Windows included, needs no new code; another kind of source is one more method in `DeviceMonitor`.
- **Measuring is read only.** What may be changed is a separate thing, below. "Run the command … on Server One" is refused, and never runs here instead.
- **Who can read Netdata:** any device on the tailnet, because Netdata has no login of its own there. Tailscale is what lets JARVIS in; no port is public.
- **The report** (`scripts/linux/monitor/install.sh`, run on the other machine): an account without password, sudo or Docker access, whose key is limited to JARVIS's
  Tailscale address and to one report. A separate service without network runs `docker ps` every 15 seconds for it. `--remove` takes it all away.
  JARVIS's key is `/opt/jarvis/data/monitor/key`: readable by the service only, never in a log, the memory or a prompt.
- What isn't measured is said to be missing. A machine that doesn't answer is said not to, and one that answers with another identity isn't used.

## Changing things on his machines

"Show me the logs of wcs-web on Server One", "any errors in its logs?", "restart it", "stop the container …", "close Firefox on Server One", "undo that",
"what did you just do?", "what can you control on Server One?".

```
request → ControlDialog (rules only, no model) → looking: at once
                                               → a change: "Shall I restart the container wcs-web on Server One?" → his yes → done once → looked at again → told, remembered
   → RemoteHands: this machine's own socket, or SSH to the account jarvis-control (over Tailscale; the machine's host key must match)
   → on the machine: /usr/local/lib/jarvis-control/act, which checks everything again against /etc/jarvis-control/allowed
```

- **Install** on JARVIS's own server: `sudo bash scripts/linux/control/install.sh local`. On another machine: `sudo bash install.sh "KEY" ADDRESS` with JARVIS's
  key (`/opt/jarvis/data/control/key.pub`) and Tailscale address. Then `control` in `devices.json` (example: `config/devices.example.json`). `--remove` takes it all away.
- **Approving** is done on the machine itself, by its owner: `sudo jarvis-control allow container wcs-web restart`, `allow service nmbd logs restart`, `allow app firefox close`, `deny …`, `list`.
  At first JARVIS may read the containers' logs and nothing else, and the main switch is off: `sudo jarvis-control changes on [MACHINE…]`. The machines named there must
  not be able to reach this one's SSH; it asks Tailscale for the rules in force and stays off when they can. `changes off` works at once.
- **What can go over the line** is a fixed verb, a kind and a plain name. There's no command, shell, sudo or Docker socket in it anywhere, and the model has no tool for any of this (it lost `run_command` too).
  SSH, Tailscale, Docker, the login and JARVIS himself are never touched, even if they're put in the list.
- **The yes** is for one action on one thing on one machine: it must come next, from the same place, within a minute. The machine gave out a one-time token for exactly that action and takes it once.
- **Afterwards** the machine is looked at: a restart counts when it's a new start that still runs three seconds later and isn't unhealthy. A lost connection is said to be that, and nothing is tried twice.
- **Undo:** a stop and a start can be taken back (asked first, too). A restart can't, and a closed app can't be opened from here. An app is asked to close and never forced.
- **Logs** are summed up by rule and shown to him only: never to the model (strangers write in them), never into JARVIS's log or memory. Passwords, keys, addresses and numbers are blanked.
- **Record:** `data/actions.json` and the audit log here, and `sudo journalctl -t jarvis-control` on the machine.
- **Trying it:** `sudo jarvis-control test on` makes a harmless container and service, both called jarvis-test, that go by themselves after 30 minutes. `bash scripts/linux/control/test.sh` tests the helper without root.
- **The Windows PC** will be one more way in `RemoteHands` and a helper of its own there with the same lines; asking, confirming, remembering and undoing stay as they are.

## Watching, incidents and notifications

"What happened?", "why is the swap so high?", "how serious is it?", "what should I do?", "tell me more", "has this happened before?", "did anything go wrong last night?".

```
Watcher, every minute (containers and the SSH report every other one)
   → DeviceMonitor (the same readings as his questions) → Checks (against the limits) → Incidents (has to last, told once, over when it's good again)
   → Causes (what uses the most, what grew in the last hour, is anything really waiting, what else is wrong) → Telling → PushSender → iPhone
```

- **Read only.** The watch never restarts or changes anything; recommendations are his to carry out, or to ask for (below).
- **Settings:** `/opt/jarvis/config/watch.json` (all of them with their defaults: `config/watch.example.json`): limits, how long, cooldown, reminders, quiet hours, other limits per machine.
- **Known changes** (`known`): "one RAM stick is on loan". What they explain (full swap, less RAM) is written down and explained, not sent. Real shortage (`memory`, `pressure`) always is.
- **Maintenance:** "I'm going to restart Server One, give me an hour", "maintenance is over". What's still broken afterwards is told then. "Mute notifications for two hours."
- **What's sent:** warnings and worse, everything of one machine in one message, once an hour at most for the same thing, a critical one again after 6 hours, and that it's over.
- **History:** `data/incidents.json`, 90 days, readable by the service only. `jarvis alerts` shows it. After a restart he goes on where he was.
- **Notifications** are Web Push, which iPhones support for a page on the Home Screen (iOS 16.4 and later). No app or account is needed, and the sideloaded app can't have Apple's own push.
  Each message is encrypted for that one phone; Apple carries it but can't read it. The phone confirms it arrived while Tailscale is on; receiving works without.
- **Signing a phone up:** once `sudo tailscale serve --bg --https=443 http://127.0.0.1:47833`; then on the iPhone in Safari `https://SERVER.TAILNET.ts.net` > Share > Add to Home Screen, open
  Jarvis Alerts there, and type the code from `jarvis alerts pair`. `jarvis alerts test` says whether it arrived.
  That page has its own door, apart from the phone link: signing up with a code is all it can do, and nothing about the servers can be read there.
- **More machines:** an entry in `devices.json` is watched as it is. A PC isn't reported for being off (`"always_on": true` changes that). A camera or smart device is a new kind of source
  that gives `Finding`s; history, telling, maintenance and notifications then work unchanged.
- **If this server is off,** nobody watches. When it's only offline itself, it doesn't blame the others.

## Automations (n8n)

"Jarvis, check your automation system" asks n8n on this server now and tells what it answered. "What workflows do you have?" lists the approved ones; so does `jarvis automations`.

- **The list** is `/opt/jarvis/config/automations.json` (example: `config/automations.example.json`). What isn't in it can't be run, and the model has no tool for it. A mistake in the file turns all of it off; the log says which.
- **A new workflow:** in n8n a Webhook node (POST, path `jarvis/v1/NAME`, Header Auth with the credential "Jarvis Webhook Key", respond with a Respond to Webhook node), publish it, add an entry with
  what it does, its `phrases`, `parameters` and `permission`, then `sudo systemctl restart jarvis`. n8n gets the parameters and a `request_id` as JSON; `message` in its answer is read out,
  and `"ok": false`, `"status": "error"` or `"error"` counts as a problem.
- **Permission:** `anyone` (no question, only for what just reports), `owner` (his phone, the command line, his recorded voice), `confirm` (the owner, and a yes to exactly that; the default).
- **One way only:** JARVIS calls `http://127.0.0.1:5678`; the containers can't reach JARVIS, and other addresses aren't accepted in the list. A request is never repeated by itself.
- **The key** is in `/opt/jarvis/n8n.key` (root's, group jarvis, 640) and, encrypted by n8n, in its credential. **The Webhook node must be version 2.3
  or later:** older ones write the key into every run record, in plain text. An editor tab that still shows the older node can save it back, so reload n8n's tabs after such a change. After a publish n8n
  answers with the version before for some seconds, until its publication queue is empty. In the workflow's settings, don't save successful, failed or manual runs. The nightly backup leaves run records
  out, and fails with a warning when it finds the key in n8n's data.
- **Its installation** is in `/opt/n8n`; the same files are in `scripts/linux/n8n`, with placeholders for this server's Tailscale name (`compose.yml`) and for the devices that may open n8n (`Caddyfile`). `/opt/n8n/.env` holds
  `N8N_RUNNERS_AUTH_TOKEN` and is never in Git. Backups: every night at 03:30, the last 14 in `/var/backups/n8n` (root only); how to restore one is at the top of `backup.py`.
- **The workflows that come with JARVIS** (weather, news, currency, prayer times, Wikipedia, website check, translation, world time) are in `scripts/linux/n8n/workflows`; `registry.json` there says what he may say for each.
  `sudo ~/jarvis/deploy` imports and publishes them with JARVIS's key and puts the list in `/opt/jarvis/config/automations.d/assistant.json`. An entry with the same id in `automations.json` wins. They use free public
  sources without an account; what's looked up or translated goes to those sites. Without a fitting phrase, a word from `hints` lets the model choose among them; anything but a report is asked about first.

## The assistant: agenda, routines, briefings, memory

By rule, not by the model (`src/Jarvis.Core/Assistant`, `src/Jarvis.Server/Assistant.cs`). On the TV's speaker and as a notification on the iPhone; in his quiet hours (23:00 to 7:00 until he changes them) only timers and alarms are said out loud.

- **Reminders, timers, scheduled requests:** "remind me tomorrow at 5 to call mum", "make it 6", "snooze", "set a timer for 10 minutes", "every weekday at 9 open Firefox", "what's on my agenda?", "cancel the reminder about …".
  Only what's done by rule can be scheduled. Missed by over 15 minutes (server off), a request is skipped; a reminder is told late. Kept in `data/agenda.json`.
- **Routines:** "create a routine called movie night: open Firefox, set the volume to 60", "movie night", "what are my routines?". Kept in `data/routines.json`.
- **Briefings:** "good morning", "evening briefing" any time. By themselves only after he chose a time: "set my morning briefing to 7:30", "evening briefing every weekday at 9 pm", "when is my morning briefing?", "turn off my briefings".
  Morning, evening and weekly ("weekly briefing every Sunday at 6 pm"). "What's in my morning briefing?", "remove news from my morning briefing", "add prayer times to my weekly briefing". What isn't connected is left out.
- **Tasks** (`data/tasks.json`): "add a task to finish the essay by Friday, high priority, with subtasks outline and draft", "add milk to my to-do list", "I need to submit the lab report by Monday at 5 pm", "what are my tasks?", "what's overdue?", "mark number 2 as done", "move the essay to Sunday", "make it high priority", "weekly task summary". One that repeats moves to its next date when it's done.
- **Automations** (`data/agenda.json`): "every two hours, check your server health", "notify me if RAM stays above 85 percent on Server One", "notify me if github.com goes down", "show me my automations", "pause/resume/delete the health check", "change the RAM alert to 90", "stop sending that notification", "did any automation fail?". They can only do what he can ask for by rule; nothing here takes code.
  A check that comes several times a day tells only when something is wrong, and once when it's fine again ("tell me every time" changes that). An alert has to last, comes once, and again after an hour at the earliest. In quiet hours both wait. The last 300 runs are in `data/automation-log.json`, with what was skipped because the server was off (a briefing still comes up to three hours late).
- **Speaking up by himself:** a deadline that's near or has passed, an important reminder an hour ahead, usage far above what's normal on that server (learned for two days first, `data/usual.json`), the same thing failing three times. Each once, at most six a day, none in quiet hours unless urgent. Off until he says "turn on task nudges": the evening list of what's still open. "Show me my notification settings", "quiet hours from 11 pm to 7 am", "turn off unusual usage", "at most 3 notifications a day", "stop suggestions". "Stop sending that notification" turns off whatever came last, one of these too, also after a restart.
- **Research:** "research solid state batteries", "is it true that …", then "what does Reuters say?", "how sure are you?", "compare them", "tell me more", "give me the links", "what did you find about …?". n8n reads Bing News, Google News, Wikipedia and Crossref (free, no account); JARVIS compares. Every sentence is a source's own, with who and when; what two publishers say, what one says, and what's only expected are kept apart. He compares words, he can't check facts.
- **Email, calendar, Canvas (read only):** `jarvis connect google FILE` (docs/GOOGLE_SETUP.md) and `jarvis connect canvas` (Canvas > Calendar > Calendar Feed), on the server only, never in a chat. "Any important emails?", "what's on my calendar tomorrow?", "what assignments are due this week?". The sign-ins are in `data/google.json` and `data/canvas.json`, for the service alone. Canvas's feed doesn't say what was handed in. `jarvis disconnect google` erases it. Until they're connected they count as waiting for him, not as failed.
- **Time zone:** "set my time zone to Oregon". What's set for 8 o'clock stays at 8 o'clock.
- **Unfinished, suggestions:** "what's unfinished?", "any suggestions?": from his tasks, servers, habits and what he said he likes.
- **On the iPhone:** the Jarvis Alerts app has tabs for automations, tasks, history and settings (also what JARVIS remembers). Tailscale only, and only for a phone that signed up for notifications. The dashboard (`http://SERVER:47830/`) shows only the numbers: active, scheduled, open tasks, failed.
- **Past conversations:** "what did I ask you yesterday?", "what did you tell me about the router?", "delete our conversation history". `data/history.jsonl`, 90 days, never with passwords or codes in it.
- **Maintenance:** "is any maintenance needed?". Something urgent on this server is told once a week at most, at 11:00; "stop suggestions" ends it. He only advises.
- **City:** "set my city to Dubai" for the weather and prayer times. **Arabic** for all of this in writing; the room voice and speech-to-text only know English.
