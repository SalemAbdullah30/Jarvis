# Next steps

## 2026-12-28 (22:30): the server closed to everything but Tailscale

docs/SECURITY.md. New: `sudo ~/jarvis/harden` (firewall, SSH with keys only, containers, a way back by itself), `scripts/linux/guard` (security watch), `SecurityEvents.cs`, `HomeNetwork.MayEnter`, limits in `LinkServer`, fixed ports for device searches.
Found before it: no firewall; SSH with passwords and the door both open to the home network; the program in /opt/jarvis/app could be changed by the jarvis account; his account in the unused group lxd.
Verified: 528 tests; the guard run once without root; the script's syntax and its parts that only read. Server 1 wasn't looked at.
First run on 29 December: stopped at its first check, because Ubuntu 26.04's `sort` follows the language and its `comm` doesn't; it went back, but only the firewall and SSH. Both fixed, and the way back now covers everything.
Second run: containers, firewall and SSH went through with everything still answering; then the watch crashed at its first look (`KeyError`, only when nothing is wrong) and took the rest back with it. Fixed, and it comes last now and by itself. The way back restored everything, checked.
Third run: everything went through, then it waited in vain: Blink had put all new windows into the one connection from before, so nobody signed in. The script says that now, gives the command that makes a real one, and waits without its window. It went back by itself, everything checked.
**NOT RUN:** the confirmation with a real new connection, and the watch as root.

## 2026-12-27 (15:45): devices added from the app (3.7.0)

docs/DEVICES.md. New: `Jarvis.Core/Home`, `DeviceCards.cs`, `HouseBrands.cs`, `PhoneRegistry.cs`; `/phone/integrations`, `/phone/registry`, `install` with a computer's pairing code, `forget` for a TV, agents that update themselves after a yes.
Verified: 526 tests (names and rooms, what's turned off, pairing steps, key handling, which addresses are allowed, broken mDNS packets, what each brand's answers mean, MQTT over a real line). Server, `Jarvis.App` and the Windows agent build without warnings.
On the real home network, before installing: the search finds the TV by mDNS and SSDP in 5 seconds, and the Cast driver connects to it and reads its volume (34 ms).
**No light, plug, hub, Wi-Fi speaker or network camera is in the house**: those drivers follow the makers' descriptions and have never met a real device. The first one he adds is the test.
NOT RUN: the installed service (after the deploy: the search, the registry, permissions, the TV); the app's Add Device screens on his iPhone; an agent updating itself (possible from 3.7.0 to the next one).

Since 3.6.0 was installed on Server 2: with no monitor connected, "open YouTube", "open Files", the two side by side, and a picture of the screen in the app's way all worked on its real desktop. Still NOT RUN: live video of that screen on the iPhone, the cable in and out, a restart without a monitor, Server 1, Windows.

## 2026-12-27 (14:00): computers without a monitor (3.6.0)

Server 2's desktop died at 12:57 when its cable was out: a state request from the app took a screenshot while GNOME had no screen, and GNOME 50.1 crashes on that. Reproduced, and now checked first in both the helper and the extension.
New: a virtual 1920x1080 screen on Ubuntu while no monitor is connected, a live picture that goes on by itself when the screen changes, the same for Windows with a driver (docs/DEVICE_AGENTS.md, "Without a monitor").
Also fixed: the live picture of a virtual screen was one line high (GStreamer got a nonsense pixel shape from it).
Verified in a separate GNOME 50.1 on Server 2 without any monitor and without its graphics card: the virtual screen, windows placed on it, live picture, capture, and the screen taken away for 2 s during a live picture (gap 2.3 s, the window where it was).
NOT RUN: the real desktops of Server 1 and Server 2 without a monitor, pulling the cable out and putting it back, two apps side by side there, a restart without a monitor. NOT RUN on Windows: all of it; it builds, and the installer's syntax and settings file were checked.

## 2026-12-27 (13:00): Server 1 connected as "Main Server", and what that showed (3.5.1)

The app said "agent isn't installed" while it was connected. Four faults, all ours:
1. The id came from the typed name, so "Main Server" became a second computer (`main-server`) beside the built-in `server1`. Now a computer is the machine at its Tailscale address (docs/DEVICE_AGENTS.md); the app's list has no built-in entries.
2. The window extension was on GNOME's list of disabled extensions, which wins over the enabled one. Turned on there with his yes; the installer now clears it and says whether window control works.
3. Firefox (a snap) can't start under the agent's `NoNewPrivileges`, and `gio open` didn't say so. His own systemd starts it now. Reproduced and fixed with Firefox on Server 2.
4. "… and make it to the left side" wasn't an order, so the model answered and made something up. Said that way it's an order now, and an order for a computer that's away says so.
Reconnecting, from the logs of both: after his logout and login in 33 s, by itself; at 12:23 Server 2 lost its network for a minute (the TV and the internet too) and the agent came back.
Verified on Server 1's real Wayland desktop with 3.5.0: open, left, right, minimize, bring back, maximize, side by side, close. NOT RUN until 3.5.1 is installed on both: YouTube there, and the merged entry.

## 2026-12-27 (12:30): one JARVIS, several computers (server 3.5.0, agents for Ubuntu and Windows)

How it works, how to install, and the app's requests: docs/DEVICE_AGENTS.md. New: `Jarvis.Core/Devices`, `ComputerHub`, `PhoneComputers`, `PhoneHome`, `ServerBrain.Computers`, `UbuntuWorker`, `ScreenStream`, `src/Jarvis.Agent`, `scripts/windows-agent`, `scripts/linux/agent`.
Verified: 513 tests, among them the signed line (a wrong key, another connection, a repeated and a turned-back message are refused), which computer is meant, production rules, and lights with a stand-in driver. Server, `Jarvis.App` and the Windows agent build without warnings, and both install packages were built.
On Server 2's real desktop: the live capture of the screen (8 seconds, 9 % of one core, nothing kept) and the agent's own check, which found every ability.
**NOT RUN:** the agent on Server 1; every part of the Windows agent (built on Linux, never started on Windows: installer, service, windows, input, live screen, waking); a live screen on the iPhone; the dashboard on the TV by voice.
**Not there:** any light (the brand isn't known; `IHomeDriver` is ready); control of Server 1 while nobody is signed in to its desktop.
The limited agent for Server 1 (below) is replaced: he asked for full control there, with production protected by `AgentGuard`.
Live camera video, below, has since been verified through the installed service on 3.4.0: 0.6 s to the first answer, about 30 pictures a second, 77 to 91 ms behind. Still NOT RUN on his iPhone.

## 2026-12-27 (11:00): the iPhone app 2.1.0, server 3.4.0

How it works: ios/README.md and docs/LINUX_SERVER.md, "The iPhone app (2.1)". What he has to provide himself for email, instant alerts and the second TV: docs/ACCOUNTS_AND_ALERTS.md.

New on the server: `Accounts.cs` (several Google, Microsoft and iCal accounts; `google.json` is taken over and left in place for going back), `Jarvis.Core/Mail`, `CalendarTalk`, `IcsCalendar` (repetitions, time zones),
`CanvasReport` (an empty calendar is a connected one), `VizioLink`/`TvPlaces`, `ApnsSender`, `PhoneMore.cs`, `RemoteInput.cs`, `Jarvis.Core/Phone/PhoneBooks.cs` (conversation names, charts, memory kinds).
Notices are kept for the app also when no phone is signed up. Apple's push is used once there's a key and an app that got a token; otherwise the Jarvis Alerts page as before, never both.

Live video in the app (its code is from the server's own session, below) is part of this version.

Verified: 506 tests; the server built and started once on another Linux machine, and every new request, signed, answered there (without accounts, desktop, TV or models, so mostly what it says when those are missing).
The app: compiled and unit-tested by GitHub, unsigned IPA.
**NOT RUN:** everything on his iPhone; Google and Microsoft sign-in, reading, drafts, sending and events with real accounts; his real Canvas feed; the VIZIO TV (written from its published interface, never tried on one); Apple's push;
touch control, folders and windows on Server 2's real desktop; voice enrolment from the app; the switch between computers with the TV.
Not built: Home Screen widgets and Live Activities (they need a second signed part and an App Group), remote control of Server 1 and of the Windows PC (agent not installed, PC not linked), Canvas grades and announcements (need an API token OSU allows).

## 2026-12-27 (11:00): cameras live in the app

He asked for live video of his desk and got "I can't find an app called live video", or one picture. Three causes: a live view asked for on the phone was turned into a picture on purpose (`Pictures`), wordings without "camera" went to the desktop, and there was no video encoder on the server.
Now: docs/LINUX_SERVER.md, "A camera live in the app". Code: `VideoTalk.cs`, `LiveVideo.cs`, `V4l2Cameras.WatchAsync`; in the app `LiveVideo.swift`, `LiveView.swift` (branch `ios-2.1`, version 2.1.0).
Verified with this code and both real cameras, in a throwaway program and not yet the service: 30 pictures a second, 80 ms behind the camera, 2.5 Mbit/s, first picture 0.1 s after connecting (0.5 s after asking); one decoded and looked at; a still for his eyes during the stream; the other camera in the same
connection after 1.1 s; at 0.56 Mbit/s it stepped down to 360p and stayed under 0.2 s behind; the camera closed within a second of the end. 499 tests, no warnings.
NOT RUN: through the installed service, on his iPhone, over mobile data, for hours.

## 2026-12-27 (03:30): the TV's HDMI numbers were wrong

He asked for HDMI 1 and got 2, asked for 2 and got 3. The cause: the code took the first MediaTek input that showed Server 2 (`HW5`) for HDMI 1 and counted on from there. Nobody had read the number on the TV. No menu steps or counting from zero were involved.
Now the numbers are learned from what he reads on the TV (docs/LINUX_SERVER.md, "Which input is which"); the old guesses are dropped at the first start. A first request during the TV's screensaver also failed; the screensaver is now closed first.
Verified by tests only, with a simulated TV in three different orders: all three inputs from each other, twice, from Home and from the screensaver. NOT RUN on the TV: all of it, until this is installed and he has answered `jarvis tv learn`.
The desk camera: it left the USB bus at 02:30:45, 25 minutes before the deploy, and its port got only errors (-71) when it tried to come back. Not the software. NOT RUN: the camera checks, until it's plugged in again.

## 2026-12-27 (03:00): the Android TV, and which computer is on it

How to use it, what this TV does and doesn't obey, and the app's part: docs/LINUX_SERVER.md, "The TV, and which computer is on it". Code: `Jarvis.Core/Tv/TvTalk.cs`, `TvLink.cs`, `tv-remote.py`.
Verified on his real TV with this code, in a throwaway program and not yet the service: pairing; volume, mute, power off and on, Home, YouTube, Netflix and Prime Video, each as the TV reported it; an app that isn't installed is said to be
missing; started with a wrong address it found the TV by its Bluetooth address in about 20 s. Server 2's picture came up: **he saw it** (its HDMI number was taken wrongly, see above). The limited agent ran for a moment on spare ports here: it refused commands, files, pictures, typing, terminals and the microphone.
493 tests; server and Windows app build without warnings.
**Not confirmed: HDMI 2.** The TV opens its inputs, but server 1's cable is faulty and a new one is coming, so nobody has seen its picture there.
**His voice isn't heard while the TV shows HDMI 2**, until a speaker is connected or the agent on server 1 is approved. A test tone at normal volume wasn't found by the BRIO's microphone, so which input is showing can't be checked by sound that way.
NOT RUN: all of it through the installed service, by voice and from the app; the output moving to another speaker; a real change of the TV's address; anything on server 1 (see docs/DEVICE_AGENTS.md).

## 2026-12-27: the iPhone app 2.0.0, and the server's screens for it

How it works: ios/README.md and docs/LINUX_SERVER.md, "The iPhone app (2.0)". The app is rebuilt in SwiftUI (iOS 17 and later) with five tabs; `PhoneApi.cs` gives it cameras,
machines, his day, automations, n8n, memory, history and his voice, signed as before and through Tailscale only. Version 0.1.0 stays on the "iphone" release and in the tag or
branch `ios-0.1.0`; 2.x goes to "iphone-2". Same bundle identifier and Keychain entry, so the same certificate keeps the pairing.

It also shows what the server's own session added that night: pictures in the conversation, the steps of an order, live vision, and the room's microphone, speakers and volume.

Verified: 490 tests with both merged; every new request, signed, against this server built and run on another Linux machine without cameras, models, n8n or accounts (so mostly what it says when
those are missing). The app in the iPhone simulator, iOS 26.5, against a stand-in with made-up answers: pairing by name, by Tailscale address and by full name, a wrong code, plain
HTTP to anywhere else blocked, conversation, a confirmed restart, interrupting, a connection lost in the middle of an answer, history, live preview, looking and reading,
machines, day, forms, automations, memory, notifications, being unpaired; large text; a pairing in 0.1.0's format is read.
NOT RUN: anything on his iPhone (signing, keeping the pairing, microphone, speech, hands-free, Arabic speech, Face ID, the camera, AirPods and AirPlay); the new requests on the live
Server 2 with its cameras, vision model, voice, n8n and Server One; the PC's cameras and Wake-on-LAN.
Not there: speaking on the PC or a TV from the app (the PC's JARVIS has no request for it, and there is no TV driver); restarting or shutting down a whole server (not on
the approved list, on purpose); names of Server 2's own containers (JARVIS has no Docker access there).
## 2026-12-27 (00:45): the first run on the live server, and what it got wrong

Run through the signed phone API with a temporary pairing ("Claude test"), each answer compared with GNOME's own list of windows, the disk, `wpctl` and `playerctl`.
Worked: both cameras live side by side on the TV; "Open Firefox, go to YouTube, open my home folder and put both windows side by side" in 1.1 s; tabs listed, switched and closed; YouTube searched, first video played, paused,
full screen and back; files found by day, moved, undone, renamed, trashed after a yes, restored (disposable files); sound to the TV and back; windows placed, side by side, undone, workspaces; a photo and a screenshot
fetched by number; live vision on two cameras for 20 s with "what did I just do", stopped per camera and at once (6 % of one core; GPU memory 2.7 GB before, 5.3 of 6 with the vision model loaded).
Wrong, corrected in 8f766fe and df15776, **NOT RUN live until the next deploy**: "Take a photo of my desk and show it to me on the TV" described it and showed nothing; the longer one showed it twice; "put it where it was before"
put a photo from minutes earlier on the TV; "go back" left the browser; "go to YouTube" stayed on the open video; another tab "in Firefox"; one folder up from a folder in Documents; a folder beside an app.
New and NOT RUN live: the planner's list of tools (measured with qwen3:1.7b by itself: 0.3 to 0.6 s a part; it also makes steps out of remarks, so a rule decides first), `last.steps`, `doing`, `/phone/tools`.
The desktop key was replaced on 27 Dec: a developer's session had used it for a request. No copy of it was found in the logs, the repository or the session's files.

## 2026-12-27 (00:30): the L80 microphone, "Hey Jarvis", and sound through the desktop

How it works and what the app has to send: docs/LINUX_SERVER.md, "The room microphone and the wake word". Code: `RoomAudio.cs`, `SoundDoor.cs`, `OnnxRuntime.cs`, `VoiceLoop.cs`, `Alsa.cs`.
Verified on this server with the real L80, TV, models and echo canceller, by a second copy of the server beside the live one, which isn't changed until a deploy:
- Him in the room: "Hey Jarvis", then "How are you today?", "Minimize Firefox", "Bring back Firefox" without it. Talking over an answer stopped it three times.
- His voice on the TV at 85 %: whisper reads it in the plain sound and finds nothing in the cleaned one; a 17-second answer neither stopped nor woke him. Five made-up voices: "Hey Jarvis" 0.96 to 1.00, "Hey Travis" at most 0.23.
  Only "Jarvis" in the middle of a sentence can also wake him (0.43 to 1.00).
- The L80 turned off and on in PipeWire, and the helper restarted: hearing again within 2 to 4 seconds.
**The L80's own output makes no sound in the room:** neither its microphone nor the BRIO's heard anything played there at 87 %. It takes sound without an error. Perhaps it's only a headphone socket.
NOT RUN: the installed service; pulling the plug; a real restart of the machine; `jarvis enroll` with the L80; the app (the room screen isn't built in it).

## 2026-12-27 (00:20): pictures, live vision, files and the browser

How to use it, and what the app has to send: docs/LINUX_SERVER.md, "Pictures, live vision and everyday orders". From his three failed requests at 23:25 on 26 Dec ("… take a photo and show it to me").
Verified: 482 tests; server and Windows app build without warnings. On the real desktop, piece by piece and not through JARVIS: the picture window on the 4K TV (first picture 385 ms, then 20 to 100 ms, 253 MB while
open); reading a YouTube page (26 things before, 119 now, 0.37 s) and playing a video by clicking it by name; pausing with playerctl. Both real cameras together for 20 s: no movement seen on a still desk,
8 % of one core. FilePick, HomeFiles and FileTalk on a real throwaway folder.
NOT RUN until it's installed: all of it through JARVIS himself, by voice, phone or room; live vision with the model; "send to my phone" (the app can't show pictures yet); switching the real sound output; the lock.
Still to do: the outcome of each step for the app; wider orders for the model's planner; the main PC.

## 2026-12-26 (23:15): the cameras, understood and never out of date

From his test on the iPhone. What was wrong, from the live log:
- "Looking at the desk what do you see" → "Which app do you mean?": vision was recognised by whole sentences; the rest went to the desktop, where the small model made up a window order.
- "OK switch cameras and look at me" → an old thumbs-up: not recognised either, so it went to the conversation. **No picture was taken.** What was seen before was in the conversation's
  history, and qwen3:1.7b said it again. The camera buffers weren't the cause. "What colour is it?" also gave the vision model the old answer, which it then half repeated.
Now: requests are read by step (`VisionTalk.Understand.cs`); sightings are in `VisualMemory`, not in the conversation; frames are checked by the driver's clock (`V4l2Cameras.Fresh`,
`CameraBook.TakeAsync`); "what changed" and "still" check single claims, yes or no, in the new picture.
Measured: qwen3-vl isn't at fault and stays. Asked for the difference between two pictures it invents one when there's none; single claims were right 8 of 8 comparisons. qwen3:1.7b can't
judge whether a request needs eyes (17 of 32), the vision model does it better (25 of 32), so rules come first and advice, prices and films never reach the judge.
Verified by a second copy of this build beside the live one, through the signed `/phone/ask` the iPhone uses: his conversation and about 60 other requests, three in Arabic; scenes changed between requests
(thumbs-up and none, a juice box there and gone) through the PC camera protocol, and the two real cameras: frames taken 9 to 18 ms after asking with the camera open, 1.1 to 1.9 s when it had to start.
NOT RUN: him in front of the real camera, changing gestures; the main PC's own cameras; by voice in the room. Answers to Arabic are in English.

## 2026-12-26 (22:40): the vision model on the live service

The first deployment couldn't look: "the vision model didn't get ready within 40 s". Cause: on this card NVIDIA's driver compiles the model's program at the first
start (46 s) and again at the first picture (46 s), and keeps the result in the account's home. The service may only write to data/, so nothing was kept, and each
question started over and was cut off at 40 s. The copy tested before ran as the owner, whose cache was full. Now `CacheDirectory=jarvis` keeps it in
/var/cache/jarvis, and JARVIS looks at a practice picture when he starts; a new driver or Ollama is compiled then, not when he's asked.
Verified with the service's conditions (no writable home, empty cache): 92.5 s once, 1.7 s at every start after; the conversation model's first word 0.12 s during a
look, 0.06 s otherwise. `qwen2.5vl:3b` compared and not chosen: a foot on an empty carpet, 3 to 4.4 s a look (2B: 2 to 2.5), out of memory reading text beside qwen3:1.7b.
`sudo ~/jarvis/deploy --check camera` runs the live checks without installing, for after a restart. NOT RUN: a new NVIDIA driver on the live server.

## 2026-12-26 (22:10): two webcams, and a camera client for the main PC

How it works: docs/LINUX_SERVER.md, "Cameras". Code: `src/Jarvis.Core/Vision`, `Sight`, `VisionProcess` and `V4l2Cameras` in the server, `src/Jarvis.Camera` for Windows.

Verified on this server with the real cameras and models, by a second copy of the server beside the live one: 459 tests; both cameras at 800x448 and 1920x1080; every
command by text, English and one in Arabic; follow-up questions; "remember what's on my desk"; a look in 3 to 5 s, reading 8 s a camera; both models together in 4.8 GB;
the vision model closes when idle and with JARVIS; pairing, previews and refusals on the dashboard; a second computer's cameras over the Tailscale address, played by a
Linux program with the client's own link code. Free photos: a person, a pen in a hand (two), a cup; a made-up receipt read word for word. An empty room and a foot weren't
taken for him. That took a second try: asked with fixed fields, the model invented a man in a shirt and tie, so questions no longer assume anything.
Checked by `sudo ~/jarvis/deploy camera`: the installed version, and the desk camera taken off USB and back.
NOT RUN: him in front of the camera, a thing in his hand, his real desk (both cameras lay facing a carpet); by voice in the room; another USB port; a restart of the
server; everything on Windows: the installer (its PowerShell was never executed), the exe, the start at login, his PC's cameras.

## 2026-12-26 (21:30): phase 2, what a review before installing found

- "Stop sending that notification" forgot after a restart what "that" was, didn't cover what he says by himself, and with nothing sent went on to the model.
- A scheduled request missed while the server was off left no trace; now it's in the history as skipped. A briefing still comes up to three hours late.
- `jarvis update` replaced the app without a copy. It now saves the app, settings and data like deploy.sh, and goes back by itself when the new version doesn't answer.
- "Diagnose on my server too" (the phone's spelling of Server Two) went to the model, which opened Firefox. `DeviceTalk.Heard` puts it right first.
- The dashboard has a section with the numbers for automations, tasks and failed runs.

Verified: build without warnings, 451 tests. Installed on 26 Dec at 21:23; every live check passed. Google and Canvas wait for him to connect them.
Changed afterwards, live with the next deployment (built, NOT RUN): an account that isn't connected counts as waiting, the checks of a deployment stay out of
his history, and deploy.sh refuses a checkout that lacks what's on GitHub. NOT RUN: the way back in `jarvis update`.

## 2026-12-26 (night): phase 2, automation by conversation and speaking up by himself

How it works: docs/LINUX_SERVER.md, "The assistant". Tasks, automations and alerts by talking, history, notification policy, weekly briefing and sections, time zone, research, read-only Google and Canvas, management tabs in Jarvis Alerts. `jarvis update` installs the n8n workflows too. Code: `src/Jarvis.Core/Assistant` (`TaskTalk`, `AutomationTalk`, `Prefs`, `Insight`, `Research`, `AccountsTalk`), `Accounts`, `Management`, `ConnectCli`.

Verified before installing: all tests; the research workflow's code against the live sources; about 30 requests against the built server with an empty data folder; the management tabs in Firefox at phone size with made-up data.
Checked by `sudo ~/jarvis/deploy` on the real server: the new requests, the new workflow, and that the management page refuses strangers.
NOT RUN: signing in to Google and Canvas (needs his accounts), the tabs on the real iPhone, unusual usage (needs two days of readings), a change of time zone on the live server.

## 2026-12-26 (evening): a personal assistant

How it works: docs/LINUX_SERVER.md, "The assistant" and "Automations (n8n)". Agenda, routines, briefings, recall, upkeep, Arabic requests, eight n8n workflows, several requests in one sentence, `sudo ~/jarvis/deploy` with its own checks on the live system.

Verified before installing: the Core tests; the workflows' code against the live sources. The deploy script checks the rest on the real server.
Not there: a room microphone (none is connected; Arabic in the room also needs a multilingual whisper model), an Arabic voice, calendar and email (need his account), any driver for lights, TV or speakers, the Windows PC's agent.

## 2026-12-26: JARVIS runs approved n8n workflows

How it works: docs/LINUX_SERVER.md, "Automations (n8n)". Code: `src/Jarvis.Core/Automations` (list, client, dialog), wired in `ServerBrain` and `ServerApp`.

Verified: 430 tests; and with the real n8n 3.7.6 on a throwaway database: connected, wrong key, frozen, stopped, unpublished, a workflow that fails. On the real server an open n8n tab saved Webhook version 2 back two seconds after the import of 2.3, so the first four runs recorded the key. Fixed and checked live at 14:23: right version published, key changed, old one refused (403), run records and backups cleaned, neither key found anywhere.
NOT RUN: by voice in the room. Arabic phrases for it aren't built.

## 2026-12-25 (evening): JARVIS controls the Ubuntu desktop properly

How it works: docs/LINUX_SERVER.md, "Controlling the Ubuntu desktop"; the plan for other computers: docs/DEVICE_AGENTS.md. Nothing
Windows-specific had been written. Core: `ComputerOrders`, `Placement`, `LayoutBook`, `DesktopDialog.Wider/.Plan`, `ArabicOrders`, `FileTalk`,
`HomeFiles`, `DeviceAgent`. Server: `UbuntuAgent`, `ui-reader.js`. The GNOME extension is version 2.

- Home server 2 is GNOME 50 on Wayland: windows can only be moved through the extension, and a new extension loads at the next login.
- With the old extension everything from before works; moving says to log out and in once.
- GTK 4 counts positions from the window's frame, Firefox from its shadow. `PressAsync` compares sizes to tell which.
- gjs: Atspi's interface methods must be called through the prototype (`Atspi.Text.prototype.get_text.call`), the plain form isn't there.
- qwen3:1.7b plans well when its answer is bound to a JSON schema with only the named apps in it. It can still plan a wrong place.

Verified in an isolated GNOME 50.1 (headless, two screens, version 2 of the extension) with a copy of the server: 424 tests; Calculator, Text
Editor, Files and Mozilla's Firefox: moving, arranging, undo, layouts over a restart, second screen, workspaces, clicks, typing, clipboard, drag,
reading pages, tabs, files with the trash, Arabic orders, the model's plans; Tesseract unpacked beside it; the phone's protocol, unsigned requests
refused, and the emergency stop ending a running command. About 0.3 percent of one core when idle.
`deploy.sh` ran in a sandbox with a make-believe /opt/jarvis: install, undo, a version that doesn't start, a failure halfway.
NOT RUN: any of it on the real desktop (needs `sudo bash scripts/linux/deploy.sh`, then logging out and in), Ubuntu's Firefox (a snap),
VS Code, the real TV at 3840x2160, the real iPhone, a room mic, X11, phase 3's go-live.
Not built: the Windows agent, links to other computers' desktops, answers in Arabic.

## 2026-12-25: JARVIS may look into and change what's approved on the servers (phase 3)

How it works: docs/LINUX_SERVER.md, "Changing things on his machines". Code: `src/Jarvis.Core/Control`, `RemoteHands`, `Ssh`, `scripts/linux/control`.

Slow answers (20 seconds for "the capital of France", 25 Dec 0:29), three causes:
- The model was unloaded after 5 minutes, and loading it and reading its instructions takes up to 18 seconds. It's made ready when the app opens and at the start.
- A question dropped while the model was loading was still answered in full first: Ollama doesn't notice a cancel then. Loading is a step of its own now.
- The time stood in the middle of the instructions, so every new minute they were read again. The date stays there; the time goes with questions about time.
Same test in a copy: 1.8 seconds. The model's server also kept old prompts in RAM (2.7 GB after 12, up to 8): capped at 512 MB in `ollama.service`.

Verified in a temporary copy: 411 tests; `scripts/linux/control/test.sh` (the helper against a real throwaway service and app and a stand-in for Docker: injection, other names, used, old
and swapped confirmations, protected services, a container that falls over); the whole conversation over the phone's protocol, through the socket and over real SSH with the restricted key.
NOT RUN until he runs the installers: the helper as root in its systemd sandbox, real Docker, home server 1, the memory cap, the Tailscale check against real rules.
Changes stay off on each machine until Uptime Kuma and Portainer have their owner there and Tailscale's rules keep the internet-facing server away.
Not possible: opening an app on another machine, taking back a restart. Not there yet: the Windows PC's own helper.

## 2026-12-25: JARVIS watches the servers and tells the iPhone (phase 2)

How it works: docs/LINUX_SERVER.md, "Watching, incidents and notifications". Code: `src/Jarvis.Core/Watch`, `src/Jarvis.Core/Push`, `Watcher`, `PushSender`, `AlertsDoor`, `hud/alerts*`.

Conversation faults Salem saw on the phone, and what they were:
- An old answer for a new command: every phone, the room and notices shared one turn count. Now each phone has its own (`PhoneTurns`); the installed app needs no change.
- 49 seconds for a short question: replies read out in the room most likely held the next request up (the log fits; whether that one was read out isn't logged). Speech is outside the lock now.
- "Are all my projects running?" gave the tour of both servers: "projects" and "websites" are the services he runs.
- "Why is the swap so high?" went to the model, which made something up and promised to look. Causes are measured now; a promise with nothing done is cut from answers.
- Long overviews: only what matters, the rest after "tell me more".

Verified in a temporary copy against both real servers: 397 tests; the conversation over the phone's own protocol; a slow question overtaken by a new one (37 s before, 1 s after);
real incidents (server 1's swap with its cause, a page switched off and on, processor load on server 2) with their notifications: encrypted, through Mozilla's push service to a real
browser, shown, confirmed back, and the recovery too. The encryption also matches RFC 8291's example. About 0.4 percent of one core.
Home server 1's helper (`monitor/install.sh`) runs since 24 Dec: graphics card, 33 containers by name, and the key can do nothing else.
"Close everything" (failed on 25 Dec at 0:14) names the windows and closes them after his yes; "minimize everything" does it at once.
Installed and tested live on 25 Dec 0:28: real notifications reached the locked iPhone (outage and recovery), history and signed-up phone survive restarts.
NOT RUN: a container of server 1 really stopping (never done on purpose; tested with made-up readings),
high temperatures, disks and graphics load for real, the main PC.
Limits: when home server 2 itself is off or offline, nobody tells him. Failed units and containers are seen within about 5 minutes, pages within 3.

## 2026-12-24 (23:00): JARVIS measures home server 1 too (phase 1 of controlling all his machines)

How it works: docs/LINUX_SERVER.md, "His other machines". Code: `src/Jarvis.Core/Devices` (list, questions, sentences) and `DeviceMonitor`.
Home server 1's own Netdata, already private on the tailnet, is the source; nothing was changed there.

- Its Netdata runs in a container without the graphics card or Docker's names, so those need `scripts/linux/monitor/install.sh` there.
- Netdata counts a container's processor use per core; JARVIS divides by the cores.
- Measurements stay out of the model's history: it would repeat old ones as new.

Verified in a temporary copy: 378 tests; Salem's five questions against the real server 1, RAM, swap, temperature and uptime compared with Netdata
asked separately and with free/df here; wrong machine id, wrong certificate and closed port all refused; the SSH report against a private sshd
on this machine (no shell, no port forward, no sftp with that key).
The main PC is ready to be added: Netdata for Windows, `tailscale serve --bg --https=8443 19999` there, its entry from `devices.example.json`.
Checked with made-up Windows measurements only; the names its Netdata really uses, its temperature and graphics card have to be looked at then.
NOT RUN: the main PC (added when he's back).

## 2026-12-24 (22:00): context on the server: "bring it back", "undo that", and lasting memory

Salem's report: Jarvis minimized the browser, then failed at "Bring it back". Every order was read alone, "it" only meant the window in
front, results weren't checked, and words the rules didn't know went to a model that promised and did nothing.

- `ContextOrders`: an order's structure (verb, particle, what it points at) instead of a list of phrases. Several orders in one sentence work.
- `ContextResolver`: what "it", "that one", "the previous one", "both", "the one you closed" stand for, from the action memory and the
  real windows. Two equally likely ones: he asks.
- `ActionMemory` (data/actions.json, the last 40): what, which window, before, result. Typed text, commands and window titles aren't written.
- `DesktopDialog`: does it, watches the desktop until it shows (else says it didn't happen), records, undoes, repeats. One for the room
  mic, the phone and typed requests. Odd wording goes to the model with a fixed list of actions and windows; closing on a guess asks first.
- `MemoryTalk`: keeps lasting preferences, instructions and facts he mentions, in his words; "no, it's blue", "change my X to Y", "forget that".
- A reply that claims something no tool did isn't spoken. Requests holding a password or code aren't logged, kept or given to the model.
- Don't put desktop results in the model's history: qwen3:1.7b answered everything with "Firefox: minimized." It gets them as facts, when relevant.

Verified in a temporary copy on the real desktop: 368 tests; 31 turns with the phone's protocol, including a restart in the middle.
NOT RUN: a room mic (only the listening rules are tested), a second screen (one is connected; tested with a pretend desktop), pair-pc.

## 2026-12-24 (21:15): the iPhone app (JARVIS PC) works with home server 2 through Tailscale

- The installed app needed no rebuild. It's paired with the address `jarvis:47830`. With `its 100.x address` it said it couldn't
  reach the PC and nothing reached the server: most likely iOS (NSAllowsLocalNetworking only) blocks plain HTTP to 100.64.0.0/10,
  while short names are allowed. `jarvis pair` now shows the name.
- Server: the persona's example quips are left out (qwen3:1.7b recited them as answers); "run the command ..." goes straight to
  "Shall I run ...?"; the GNOME overview is closed before an app opens (it's up after every login and no window gets focus); the
  phone sees "ready", not "paused", when the server simply has no room mic. The TV is Ubuntu's default sound output (wpctl).

Verified on the live service: 352 tests; a client with the app's own protocol over its Tailscale address (chat, follow-up, memory across a
service restart, desktop, a command after yes); the real iPhone paired and got "Yes, sir?" to "Hey Jarvis".
NOT RUN: the iPhone on 4G/5G (it was on the home network), a reboot with this build, a room mic, pair-pc.
`jarvis update` installs GitHub's linux-server branch: push first, or it brings back the older build.

## 2026-12-24 (20:30): home server 2, on its own, on temporary hardware

Salem's request: JARVIS independent of home server 1, light models for now, everything configurable for later (16 GB RAM
and a GTX 1660 Super are planned). Now: i5-10500, 8 GB RAM, GTX 1050 Ti, Ubuntu 26.04, GNOME 50, no microphone.

- Memory on the server: `MemoryOrders` (remember, recall, forget, by fixed rules) on the shared `LongTermMemory`, kept in
  data/memory.json and given to the model. "Forget everything" asks first.
- Dashboard: GET / serves `hud/server.html` (built into the program), which reads only /status. /status gained
  model_ready and memory_facts.
- `scripts/linux/setup-standalone.sh` and `ollama.service`: Ollama v0.40.25 (checked), qwen3:1.7b (owner asked for light
  models here; the project's default stays qwen3:8b), mic off, then the installer, then this checkout's build.
- The installer offers the model named in server.json.

Verified on server 2, in a temporary folder: build 0 warnings, 351 tests; ask/remember/recall/forget, a fact surviving a
restart, a secret refused, unsigned and keyless requests refused; the dashboard at two widths; real conversation with
qwen3:1.7b. First reply 13 s (model loading), then 2 to 4 s, on the processor; through nouveau's Vulkan it was 53 s and
14 s, so Vulkan is off. The model takes about 1.9 GB of RAM while loaded.

NOT RUN: setup-standalone.sh itself (needs sudo), the services after a reboot, Kokoro, whisper, a microphone, desktop
control on server 2, NVIDIA's driver. qwen3:1.7b is weak: it answered "which team do I support?" as if it were its own team.

## 2026-12-22 (08:50): desktop control confirmed on salem-1; next home is server 2

Salem ran the update on salem-1 (GNOME 50, Wayland), logged out and in, and reports desktop control works. The one
fix it needed: his SSH/tmux sessions kept his user's systemd alive, so the new jarvis group never applied and the
helper couldn't read /opt/jarvis/desktop.key; the key is now owned by the desktop user and readable by group jarvis
(installer v3). He won't use JARVIS on home server 1: he'll install Ubuntu on home server 2 in the US and run it there,
with the command in docs/LINUX_SERVER.md (branch linux-server until it's merged into main).

## 2026-12-22 (09:00): JARVIS controls the Ubuntu desktop (salem-1)

Salem's request: everything on his Ubuntu home server, "close this, open this, switch to this"; later the same over
Tailscale on home server 2 (JARVIS's brain) and his PC, with the ears moving to his headset when the PC is on. He
chose: apps and windows, media and volume, seeing the screen, server services; clicking and typing on Ubuntu; any
command after his yes. salem-1 is GNOME 50 on Wayland (no X11 session), so window control needs a GNOME extension.

- `scripts/linux/gnome-extension/jarvis-desktop@…` (JavaScript, GNOME 46-50): D-Bus org.jarvis.Desktop on the
  session bus: Windows, Apps, App(id, activate/new/quit), Window(id, focus/close/minimize/maximize/restore/
  fullscreen/unfullscreen/monitor:N), Screenshot(path), Input(click/move/scroll/keys/text through Clutter virtual
  devices), Notify. "this" is only the window in front; keys and text refuse when nothing has focus.
- `jarvis-server desktop` (C#, user service jarvis-desktop): 127.0.0.1:47832 with /opt/jarvis/desktop.key (root:jarvis
  0640, the desktop user added to group jarvis). Opens apps (waits for the window and focuses it), switch/close/
  window states, playerctl media, wpctl volume, typing and keys, list windows, screenshots, and commands via bash as
  the user.
- Core: `DesktopCommands` (plain orders, two-step sentences left to the model), `AppMatcher`, `DesktopSpeech`,
  `DesktopToolActions`; routing: requests naming the PC go to the PC, plain desktop orders run at once, everything
  else goes to the model with tools desktop / containers / run_command (run_command only asks; the command runs after
  his yes, as him, then the model sums up the output).
- Installer: playerctl, the extension (system-wide, enabled for the desktop user), the user service, the key; tells
  him to log out and back in once. Updates now continue with the newest installer (INSTALLER_VERSION).

Verified: build 0 warnings, 349 tests. A headless GNOME Shell 46 in the sandbox with the extension: every D-Bus call
(windows, apps, focus, full screen, maximize, minimize, restore, screenshot, click, scroll, keys, typing, notify,
quit), checked on screenshots (typed text and a selection visible). End to end through the JARVIS service, the helper
and the extension with Text Editor and Files: open (focused), type (the window's title took the typed words), full
screen, exit, minimize, switch, close-this refusing when nothing's in front, a two-step request done by the model's
tools (stand-in model), "Shall I run …?" then yes (ran, summed up) and no (cancelled). Found and fixed on the way:
typing into an unfocused new window reported "Typed." but went nowhere; FirstOrDefault on a struct gave an empty
window. The installer's hand-over to a newer copy checked (v1 → v2).

NOT RUN: GNOME 50 on salem-1 (the extension tries both forms where GNOME changed a call); wpctl, playerctl and docker
from the helper (the sandbox has none); qwen3:8b choosing the tools; seeing the screen with a vision model (needs a
model download, not asked yet); home server 2, the PC, and the ears moving to the headset.

## 2026-12-22 (07:55): first run on salem-1, and the bug it found

Live on salem-1 (Ubuntu, i5-10400F, GTX 1660 Super; Ollama in Docker; TV on HDMI): the one-line install ran end to
end (whisper.cpp v1.9.6 built there, all checked downloads passed, the service started); `jarvis status` ready;
`jarvis say` came out of the TV (speaker plughw:1,3); `jarvis ask "What time is it?"` answered with qwen3:8b; the
iPhone app (JARVIS PC) paired with the server at its home address.

Fixed on the way: the installer's model download now goes through Ollama's API (Ollama in Docker has no `ollama`
command on the host); `jarvis update` failed with git's "dubious ownership" in /opt/jarvis/src (now safe.directory on
git's command line, the code folder root-owned, the branch remembered in /opt/jarvis/branch); and after his first
spoken reply every phone request failed with "the server hit a problem" and the room mic loop died: RoomSpeaker kept
a cleaned-up aplay process and asking it HasExited threw. Now the finished player is forgotten, Speaking never
throws, and an error while handling mic audio is logged once without stopping the mic. Reproduced and checked with a
stand-in aplay; build 0 warnings, 344 tests.

NOT RUN yet on salem-1: the phone asking after the fix, the room mic (no mic connected to the server yet), `jarvis
enroll`, pair-pc, Wake-on-LAN, the PC using the server as its brain.

## 2026-12-19 (16:10): JARVIS on the home server (Linux), and the server as the PC's brain

Salem's request: JARVIS working on his Ubuntu home server (salem-1). He chose the server brain, a one-command
install, and a mic and speaker on the server plus the iPhone app. His whiteboard (19 Dec) made **no wake word**
non-negotiable: "Talk to a friend, 'Can you open Steam on my second monitor?', action, return to conversation."

- **Jarvis.Core/Server** (tested): `ServerConfig` (/opt/jarvis/config/server.json), `ListenGate` ("am I being
  addressed?": his name anywhere, a request said to him, or a follow-up; another voice once enrolled, talk between
  people and long stretches about someone else are dropped), `ServerRouter` (wake the PC, is it on, server status,
  stop, stand by; PC work to the PC; questions and chat to the model), `WakeOnLan`, `HomeNetwork`, `BrainRoutes`
  (only chat/generate/tags/ps/show/embed/version and whisper health/inference; never pull/create/delete),
  `ServerHealth` (/proc and /sys parsing), `ServerPersona` (persona.md without the PC tool rules + server-persona.md),
  `BrainLink`/`BrainSigner` (the PC's signed client, home addresses only, checked again on every connection).
- **Jarvis.Server** (Linux exe `jarvis-server`): the door on port 47830 (/phone/* like the PC, so the iPhone app pairs
  with it unchanged; /brain/* for a paired PC; /status for the TV dashboard, health only; /local/* for the `jarvis`
  command, loopback + control key); room mic (arecord) → Silero VAD → whisper.cpp → voice check → gate → brain → Kokoro
  → aplay; PC link (pairs with the PC's Phone link as "Home server", signed asks with pc_quiet, waits for the reply);
  Wake-on-LAN with "Shall I turn it on?" and carrying out the request once the PC answers; audit log
  data/audit-YYYY-MM.log (0600); `jarvis mute` closes the mic. Linked, not copied: SherpaNative, KokoroEngine,
  SileroVad, SpeakerCheck (SherpaNative now loads lib….so on Linux; Windows paths unchanged).
- **Windows**: `brain` settings + `data\brain.json` from `scripts\pair-server.ps1` (DPAPI-sealed token). When paired,
  the Ollama client and WhisperSidecar go to the server (signed), the sidecar starts nothing locally, and
  ModelCoordinator.OnServer keeps the server's model loaded in gaming/standby. No pairing: nothing changes.
- **Installer** `scripts/install-linux.sh` (Ubuntu 24.04+): apt packages incl. dotnet-sdk-10.0, `jarvis` system account
  (audio group), code from GitHub built on the server, whisper.cpp v1.9.6 built from source (CPU), checked downloads
  (sherpa-onnx-core 2.0.3 wheel from PyPI pinned SHA-256; Kokoro, Silero VAD, wespeaker with the Windows script's
  pinned hashes; Whisper small.en against Hugging Face's listed hash), systemd unit (ProtectSystem=strict, only data/
  writable), `jarvis` wrapper, ufw rule for private ranges + Tailscale if ufw is active, allow_tailscale when Tailscale
  is found. Asks before `ollama pull qwen3:8b`.

Verified (Linux sandbox): `dotnet build Jarvis.slnx` 0 warnings (Windows app included); 344 C# tests passed (20 new).
Live in the sandbox against stand-ins (Python fakes for Ollama, whisper and the PC's Phone link, which checks the HMAC
with its own code): the real Silero VAD through sherpa-onnx 2.0.3's Linux library cut espeak speech into sentences;
"Can you open Steam on my second monitor?" was taken without a wake word and "We had a lovely dinner…" was ignored;
pair-pc (wrong then right code), the request passed to the PC and its reply returned; PC off → "Shall I turn it on?"
→ yes → three correct magic packets → the PC came back → the request was carried out; "no thanks"; chat with the
persona and the situation line; server status; phone pairing, signed ask/state, replayed request refused, a phone
refused /brain, model pull refused; the Windows OllamaChat, OllamaServer and WhisperClient through BrainLink against
the server; a wrong token and a public address refused; chunked bodies and the size limit; mute/unmute; the
installer (shellcheck clean) run end to end except the GitHub-release/Hugging Face downloads and systemd, then the
installed service run as the jarvis account; whisper.cpp v1.9.6's whisper-server built with the installer's flags.

NOT RUN: anything on salem-1 (the one-line install, systemd, the real mic and speaker, Kokoro speaking, whisper with
the real model, `jarvis enroll` with a real voice, Wake-on-LAN waking the real PC); `scripts\pair-server.ps1` and the
PC using the server as its brain on Windows; the iPhone app paired with the server. The PC's voice still runs on the
PC (the server's POST /brain/voice is ready; the Windows VoiceOut doesn't use it yet). No echo cancelling yet: the
mic is ignored while he talks, so "stop" can't interrupt him by voice in the room.

## 2026-12-12 (00:40): JARVIS Mobile, the iPhone app that controls the iPhone

Salem wanted a JARVIS that controls the phone itself (open, switch and close apps, type in WhatsApp or any text box,
calendar, alarms), woken by the Action Button or Back Tap, on his iPhone 15 Pro / iOS 26.

- **ios-mobile/Core** (Swift package, no iPhone APIs): CommandParser (open/close apps, home, WhatsApp and Messages
  drafts, type, alarms, timers, calendar, reminders, call, flashlight, brightness, shortcuts, search, help),
  TimeParser (times, days, durations, resolving to dates, matching alarms to "the 7 am one"), AppCatalog (about 60
  app links + the owner's own), PhoneNumbers (country codes for WhatsApp links). 11 XCTest tests.
- **ios-mobile/JARVIS** (iOS 26): on-device speech recognition that stops when you stop talking; AlarmKit alarms and
  timers (set, stop, delete one, delete all, list; checked against AlarmKit after each change); EventKit events,
  calendars and reminders (each save checked); Contacts lookup; WhatsApp/Messages drafts by link; clipboard "type";
  torch; brightness; Shortcuts by name; home screen. Apple's Foundation Models with 12 tools for anything the parser
  doesn't catch; when a tool ran, JARVIS says the tool's real result. App Intents: "Talk to JARVIS" (Action Button,
  Back Tap via a shortcut, Siri) and "Ask JARVIS" (text). Bundle id com.salemabdullah.jarvis.mobile, so it installs
  next to the PC-remote app (renamed JARVIS PC on the home screen).
- **iOS limits told to Salem:** no app can close other apps, press buttons or type inside them, or change Clock app
  alarms. "Close X" goes to the home screen; messages open ready to send; "type" copies for Paste.
- **Verified:** `swift test` (11 tests) and the unsigned Release build with Xcode 26.3 pass on GitHub's macos-15
  runner (.github/workflows/ios-mobile.yml); the .ipa is published on the "mobile" pre-release.
- NOT RUN: anything on a real iPhone (ESign signing, permissions, AlarmKit ringing, Apple's model and its tool
  calls, the Action Button, contacts and WhatsApp links, the torch staying on in the background).

## 2026-12-11 (16:00): JARVIS for iPhone (phone link + Swift app)

- **PC side:** `Jarvis.Core/Phone` (pairing code: 6 digits, 3 minutes, one phone, 5 tries; HMAC-SHA256 signed requests
  with time window and nonce; tests incl. a fixed vector and RFC 4231). `Jarvis.App/Phone/PhoneServer` listens on
  0.0.0.0:47830 only when phone.enabled, refuses non-private addresses, serves /phone/pair, /phone/state, /phone/ask,
  /phone/stop. Secrets in data\phones.json sealed with DPAPI. HUD: Voice & mic > iPhone app (switch, Pair a phone with
  the code and address, paired phones with Forget). "Answer on the phone" makes the PC stay quiet for that turn.
- **iPhone app (ios/, Swift/SwiftUI, iOS 16+):** pair screen, hold-to-talk ring with on-device speech recognition,
  typing, answers read out with an en-GB voice, settings (answer on phone, stop talking, forget PC). Built unsigned by
  .github/workflows/ios.yml on macos-15 (XcodeGen) and published on the "iphone" pre-release as JARVIS-iPhone.ipa.
- NOT RUN: the phone link on Windows (firewall prompt, LAN), the app on an iPhone, ESign signing. The Swift code is
  only compiled by the GitHub Mac build.

## 2026-12-11 (15:30): README redone with pictures

- The README leads with a banner, a download button, a screenshot of the HUD, a 3-step install picture, the welcome,
  "talk to him" (say "Jarvis" or hold Mouse 5), things to say, what he can do, how it stays on the PC, a fix-it table
  and what a PC needs. The long parts (settings, updates, uninstall, privacy, FAQ, developers) are folded away.
- Pictures in docs/images: banner, download, install, talk and how-it-works are hand-made SVGs in the HUD's colours;
  hud-home, hud-welcome and hud-voice are the real hud/ page rendered in Chrome with made-up demo data (no real PC
  data). The mini HUD has no picture yet: it's drawn by Windows and needs a real screenshot from Salem's PC.

## 2026-12-11 (13:30): 3.3.1, friends' installs (from Salem's report; his PC was off, made in the Linux sandbox)

Friends reported: mic not working, voices not installed after setup, models not installed, JARVIS "minimizes
himself" (they had to find him in the tray), the mini HUD not showing.

- **No download existed:** the workflow only made DRAFT releases, and the v3.3.0 package step failed (package.ps1
  writes to dist\JARVIS-<version>\ now; the upload looked in dist\). So /releases/latest had nothing and friends used
  the source code (build, .NET, Smart App Control). Fixed: package to dist/release, publish the release as latest on
  a version tag.
- **"Minimizes himself":** JARVIS starts in the tray and the HUD only opened from the tray or with --hud, so the
  first-run welcome never showed. Now the HUD opens on the first start (onboarding not done) and run.ps1 /
  Start JARVIS.cmd pass --hud. Windows startup (Run key, no arguments) stays tray-only.
- **Models and voices missing:** run.ps1 checks Get-SetupGaps (built, Ollama, qwen3:8b manifest on disk, Visual C++
  runtime, the 7 voice files) and offers setup.ps1 -NoLaunch. Setup falls back to OllamaSetup.exe from ollama.com
  when winget isn't there.
- **Mic meter still:** the idle mic only opened for the wake word. When the wake word can't start, the mic now opens
  for the meter only (_meterOnly), with a retry every 3 minutes instead of every timer tick.
- **Mini HUD:** cause not known without a friend's log. Startup log line and a health check (hidden by right-click
  or not); README says where it is.

Verified: 326 C# tests (Linux sandbox). Windows CI (GitHub Actions) runs the build, the C# tests, the HUD welcome test
and tests\setup\run-setup-tests.ps1 (new: model manifest path, Get-SetupGaps) on the push. NOT RUN: a friend's PC.

## 2026-12-11 (12:45): 3.3.0, Salem's version for friends, one download named JARVIS

- **What friends had was 3.2.1** (4 Dec) and the first 3.2.2 hotfix pushed at 12:30 (only the voiceprint checksum and
  the test step; the full setup fix below was made after it went up). Everything since 3.2.1 on Salem's PC goes out
  as 3.3.0.
- **Only push-to-talk works, the HUD's mic meter stands still** (friends' PCs): the wake word stream is what moves the
  meter, and it doesn't start when sherpa-onnx can't load. The startup check said "all passed" anyway. Now a wake word
  that can't start is a failure at startup, said out loud with Windows' reason (Smart App Control, the Visual C++
  runtime, or the loader's message, which sherpa's resolver now records). Setup installs the Visual C++ runtime
  (winget `Microsoft.VCRedist.2015+.x64`) when it's missing. NOT verified on a friend's PC: their log will say which.
- **Simpler download:** `scripts\package.ps1` makes `dist\JARVIS-<version>\JARVIS.zip` (a `JARVIS` folder inside),
  the source ZIP and SHA256SUMS.txt. The update check accepts `JARVIS.zip` as the portable file. Setup asks one
  question for everything needed, then skips the optional extras; it starts Ollama itself when it isn't running.

Verified: 326 C# tests (Linux sandbox). NOT RUN: `tests\setup\run-setup-tests.ps1` (3 new runtime checks, the package
checks with the new names), `scripts\package.ps1` (needs Windows), Setup on a clean PC.

## 2026-12-11: friends' installs (3.2.2 hotfix)

- **The voiceprint download failed its checksum** on two friends' PCs (3.2.1 source download). sherpa-onnx now serves
  `wespeaker_en_voxceleb_resnet34_LM.onnx` with one metadata entry appended (`feature_normalize_type: global-mean`,
  39 bytes). Checked in the sandbox: the first 26,530,550 bytes are byte-for-byte the file Salem's PC has (SHA-256
  e9848563…), and ONNX Runtime reads both. `setup-kokoro-wake.ps1` cuts the newer download back and still requires
  the original SHA-256.
- **Setup never retried the missing parts:** it counted the speech and voice files as "already downloaded" when only
  whisper's model and the Kokoro folder were there, so the wake word, voiceprint and voice detector never came after
  a run that stopped. Now `Get-MissingSoundParts` checks all 7 files; whisper and Kokoro are required, the other three
  are extras (reported, setup goes on). `setup-kokoro-wake.ps1` no longer stops at the first extra that fails.
- **Friends who skip Setup** (built with `build.ps1`, then started JARVIS): `run.ps1` and the new **Start JARVIS.cmd**
  (source copy; the portable one checks the files first and only then opens PowerShell) list what's missing and ask
  before downloading. Messages in the app and HUD say "Run Setup JARVIS.cmd again" instead of naming a script.
- **Smart App Control** (fresh Windows 11) blocked the unsigned `Jarvis.Tests.exe`: `build.ps1` runs the tests through
  `dotnet.exe`. JARVIS.exe itself is also unsigned, so on those PCs it is blocked too until Smart App Control is off
  or the release is code-signed.

Verified: 326 C# tests passed (Linux sandbox); the trimmed voiceprint file's SHA-256 checked in the sandbox.
NOT RUN: `tests\setup\run-setup-tests.ps1` (needs PowerShell; 7 new sound checks), and the scripts on Windows.

## 2026-12-09 (18:15): the box by voice, and reading which boxes aren't ticked

- **The same box asked by voice** (18:01-18:06): typed, "Do you see the box near the great posting?" worked; spoken,
  the words came out as "In price, do you see the little box near Great's posting?", "I'm looking for a small box,
  do you see it?", "Focus Brave and look for a small box, clickable box", "Collectible box near principle of
  biology", "DC the box near grades of posting", "Show me where the clickable box is near principle of biology on
  the right side". Only the exact typed shape was understood, so the rest went to the conversation ("I don't see a
  box"), the guide ("Click Dashboard", "Click Address and search bar", "Search for collectible box") or "Open search
  settings" in Claude. Now a box phrase is found anywhere in the sentence, with any of the words people put before
  "box" (small, little, clickable and its mishearings), "is" before "near", and a side ("on the right side") that
  picks between the course card on the left and the to-do on the right. "DC" is "do you see".
- **"The small box", "the clickable box"** with nothing next to it said: the boxes on screen (Claude's window last),
  the top one shown, the others named ("I see 3 boxes. This one is next to … The others are next to …"), and whether
  it's ticked. "That's not the clickable box" shows the next one. "Show it to me" / "where is it?" within 3 minutes
  means the box just asked about. "Click the box near X" clicks the box found by those words.
- **"And not checked, can you read me the bullet points?"**: the conversation made up three bullet points ("Enable
  search suggestions…") and then said "I'll call the right tool now" and called none. Now: `list_boxes` reads the
  boxes on screen by their labels, ticked or not (Canvas says it in the label; Windows' toggle state otherwise);
  "read me the bullet points" goes to the vision model; the conversation is told it can't see the screen; a reply
  that only promises ("I'll call the right tool now") is asked once more to call it.

## 2026-12-09 (17:55): "the small box near Grades posting", and questions about the screen

- **A thing said by where it is** (17:41-17:43, Canvas dashboard): "do you see the box near Grades posting?", "show
  me where the box that is near Grades posting and happy break", "there's one small box in between Principles of
  Biology and Grades posting, where is it? show it to me". He pointed at the announcement's link, said "type 'find
  box'", and the conversation claimed "I see a small box". Now the words next to it find it: a checkbox labelled with
  those words wins (Canvas calls it "Announcement Grades posting and happy break is not marked as done"), otherwise
  the box (or button, link) nearest them, on the same row first; "between A and B", "left of", "above" too. Half
  misheard is fine when the long word is right ("great posting"). With nothing on the page, the vision model looks at
  the window he was using, not the one he talks from.
- **"Do you see X?", "there's a X… do you see it / where is it / show it to me"** are answered by showing it, never by
  the conversation. "Take a screenshot and look at it, show me where…" just looks (no picture on the clipboard).
- **A guide step that's only "type 'find box'"** is not given any more: he says he can't see it by name and asks
  what's written next to it.
- "Switch back to YouTube tab", "switch back to the dashboard tab", "the tab next to it on the right / left" are plain
  commands; "…on the left" no longer counts "left" as an app ("Claude has no tabs I can see").

Verified: 325 C# tests passed (Linux sandbox). Live on Salem's PC (HUD, after "update yourself"), on his Canvas
dashboard in Brave: "Do you see the box near grades posting and happy break?", "There is one small box in between the
principle of biology and grades posting. Where is it? Show it to me." and "take a screenshot and look at it. Show me
where the small box for principle of biology" each pointed at the "…is not marked as done" checkbox in about 0.3 s,
and so did the misheard "the box near the great posting".
NOT RUN: by voice; clicking the box ("click the box near…") is pointing only for now.

## 2026-12-09 (17:40): the open tab, not a new one; scrolls stay in the app he named

- **"Open YouTube tab" goes to the YouTube tab that's open** (17:27: heard "I'll put a YouTube tab", it opened a second
  one). Only "a new YouTube tab", "another YouTube tab" or "open YouTube in a new tab" opens another ("focus Brave, open
  a new YouTube tab"). "Go to / switch to the YouTube tab", "close the YouTube tab" are plain commands; with no YouTube
  tab open, "open YouTube tab" opens one. The rule is in the tool too, so the model can't open a duplicate either.
- **"Focus Steam and on the left side scroll down to the bottom"** scrolled Claude (17:26, three times): the scroll
  after a focus is now that app's, a scroll right after "focus Steam" (or a scroll in Steam) stays in Steam for a minute
  and a half even if another window came back in front, and a window he was just asked to bring up is brought up again
  before the wheel turns. "In Steam, move to the top", "on the left side, just go to the top" are plain commands.
- **Misheard openings:** "Claude's PowerShell" is "close PowerShell" (it focused Claude); "open a new turbine
  PowerShell" is "a new tab in PowerShell"; "open a new tab in PowerShell" works like "in PowerShell, open a new tab".
- **"How many tabs are open in Brave?"** is read fresh every time and said short ("Nine tabs open in Brave. You're on
  YouTube, tab 7."); asked again, the model had answered from memory with no look.

Verified: 324 C# tests passed (Linux sandbox). Live on Salem's PC through the HUD, after "update yourself": "Open
YouTube tab" and "I'll put a YouTube tab" switched to tab 7 and the tab count stayed nine; "focus Steam and on the left
side scroll down to the bottom" and "now on the left side go to the top" scrolled Steam's list (mouse wheel over
Steam), then "focus Claude" put Claude back in front.
NOT RUN: by voice; "Claude's PowerShell" and "a new turbine PowerShell" live (tests only); the spoken tab count was
installed last and checked once.

## 2026-12-09 (16:50): tested live like a user; the bubble goes where he says, and every log phrase replayed

How this round was tested: every phrase Salem said in all 14 logs (1,198 different ones) was replayed through the
instant paths and the chat check, before and after the changes, and every changed route was read; then JARVIS was
rebuilt on his PC and driven through the HUD's ask box (the same path as speech after transcription), reading the
log and the bubble's real window position after each command. The HUD key is now written to `data\hud.key` at each
start (new each start, works only from this PC) so a test tool can type to him the way the ask box does.

- **The bubble, told where to go:** "move yourself all the way to the right top side", "sit in the top left corner",
  "go to the left side", "a bit to the left", "put the bubble in the middle", "stay put", "go back", "find your own
  spot" (`island_place`). Within the place he still picks the clearest spot; a top corner with a window's close button
  (or busy buttons) in it becomes the side just under it, and he says so. A place he's put in holds for half an hour.
  "Move yourself down" on a side goes lower down that side; the bottom edge (the taskbar) he says he can't use.
- **Told to move again, he goes further:** the first "move" takes him at least 280 px away (it was 100), the second at
  least 640, the third off that edge altogether (15:56: three hops along the top and "still covering"). The spot he
  leaves is kept clear for half an hour and the new one becomes his home, so he doesn't drift back onto it.
- **Follow-ups right after a bubble command mean him:** "still covering", "you're still in my way", "further", "move",
  "move all the way to the right side", "stay there", "go back", "put it back", "smaller". A window tool aimed at
  "island"/"yourself" is turned into the bubble's own tool (15:56: resize_window app "island").
- **He says where he went and the log shows why:** "Moving further right along the top", "Off that edge altogether:
  over to the right side". The log line has what was under him ("Claude (maximized, its title bar)") and a map of the
  ink along each edge ("top [*#*####.....@.....##.]").
- **No more promises without action:** a lead-in isn't the request any more ("I need you to…", "yes, play that",
  "actually move it…", "then do it", "do it, resize them"), so those go to the tools; a conversation reply that says
  something was done or will be done ("Opening Brave.", "I'll move to the right top, sir.") is handed to the tools
  instead of being spoken; "then do it" after a promise runs the promised request.
- **Live-test fixes:** "what's the volume?" (the model said it hadn't checked), "set a timer for 2 minutes" (the model
  named it "Focus session"), "cancel the timer", RAM answers short enough to hear, "close it" after "minimize it",
  "close this tab" right after he opened a YouTube tab (it looked for tabs in Claude), "YouTube" not "Youtube", a
  miss in Epic said in plain words.
- **Replay fixes:** "actually, put it back" is undo; "show me where is the sign in button" (it took "button" for an
  app); "don't search, just show me…", "go back and show me…"; "open a YouTube tab and search for X" is one YouTube
  search, not two tabs; "minimize, minimize Claude"; "…and make sure it's on the first monitor"; "open PowerShell in
  an administrator" isn't a folder; "you did not press anything, press it" tries again; "Minimize." alone; "go to the
  top" scrolls; "how much RAM am I using", "check my RAM usage", "that's taking much of my RAM"; "on the game list,
  show me…"; a mini HUD turned off no longer crashes the window list hook.

Verified: build 0 warnings, 322 C# tests passed (Linux sandbox, final code) and 322 passed on Salem's PC (after the
second rebuild). Live on his PC through the HUD: every bubble command above (positions read back from Windows),
Notepad open / minimize / undo / move to monitor 2 / undo / minimize / close, a YouTube search tab opened and closed,
the time, the date, the volume, the RAM, a timer set and cancelled, "ARC Raiders from Epic", "where are you",
undercover and out, "update yourself".
NOT RUN: anything by voice (typed through the HUD instead); "then do it" after a real promise (needs the model to
promise first); the bubble's moves on the second monitor; the last small wording changes (corner and middle lines,
"down" on a side) were built and tested in the sandbox and installed with "update yourself" but not re-run on the PC.

## 2026-12-09 (15:45): Steam by default, "move yourself", undo a whole request

- **Games come from Steam** unless he names a launcher (he said so, 15:39: "I don't play Epic games… if I didn't say
  the name of the launcher, it goes directly to Steam"). `gaming.default_launcher` ("steam"; "epic" or "any" for other
  people). "From Epic", "on Battle.net", "from the Xbox app", "from another launcher" (any) still work, also as plain
  commands ("open Battlefield 6 from Epic"). A game that isn't in his Steam library isn't started from Epic unasked; he
  is told where it is. A game clicked in the HUD's list starts from wherever it is.
- **"Move yourself somewhere else. You're covering the area."** went to the model, which moved Steam to monitor 2 and
  resized it. It's a plain command now (`island_move`): the bubble leaves that spot for the clearest other one (or
  tucks into the edge), and keeps off it for ten minutes. "You're in my way", "you're covering the tabs" too. He sits
  less readily over faint text now (clear means under 1.5% ink, was 2.5%), and every move he makes on his own is in
  the log ("Island: moved to the top-right corner (covered 4.2 where he was, 0.3 there)").
- **"Bring it back." put back only the resize**, leaving Steam on monitor 2. Undo now puts back everything one request
  changed (the move and the resize), newest first.
- **"Scroll up to the top on the left side."** went to the model (3.6 s): to the top or bottom, on the left or right
  side, in a named app, is a plain command.

Verified (Linux sandbox): build 0 warnings; 314 C# tests passed.
NOT RUN (needs the owner's PC): "play <a Steam game>" and "<game> from Epic"; "move yourself" over Steam's menu; undo
after a move plus resize.

## 2026-12-09 (15:30): the 15:24-15:27 log

- **"Open Discoveral group or discovered group I mean."** searched Google for "discoveral group": a correction at the
  end ("X or Y I mean", "X, Y I mean") now replaces as many words before it, keeping the verb ("Open discovered
  group"). "Discoveral" and "discovered group" are heard as "Discord" and "Discord group" (a guess: he said Discord).
- **"Close this."** with Brave in front asked the whole of Brave to close. "Close this / it / that" in Brave closes the
  page in front (the tab).
- **"Steam on the left side, scroll up."** moved Steam to the left monitor (the model). Scrolling in an app he names,
  before or after ("in Steam, scroll up", "scroll up in Steam", heard "scroll up and Steam") is a plain command that
  scrolls that app and never moves it; "on the left side" turns the wheel over Steam's game list, not the middle; an
  app behind another window that only takes the wheel is said, not scrolled blindly.
- **"I didn't say that. Bring it back."** went to the model, which moved Steam back and scrolled again. "I didn't say
  that", "that's not what I said" (with or without "bring it back") is undo: only the last change is put back.
- **"I didn't see, thank you."** got "Sorry, I didn't catch that": the repeat guard took "You're welcome." twice for a
  stuck reply. Short replies no longer count (30 letters and up), and "I didn't see", "show me again", "where was it"
  point at the last thing he was shown again.
- "Make yourself smaller" then "Smaller." → "That's as small as I get.": right; the size was already the smallest (24).

Verified (Linux sandbox): build 0 warnings; 312 C# tests passed.
NOT RUN (needs the owner's PC): "close this" on a Brave tab; "Steam on the left side, scroll up" scrolling the game list;
"I didn't see" pointing again.

## 2026-12-09 (15:05): the 9 Dec log fixes

From the log (13:03 to 15:02):
- **A tool call read aloud:** "Smaller." was answered out loud with `{"name": "island_size", "arguments": {"step":-1}}
  </tool_call>`. qwen wrote the call as text with only the closing tag, which slipped past the `<tool_call>` check.
  `ToolCallText` finds such calls with or without tags: with tools offered, Ollama's reply becomes a real call to an
  offered tool; a conversation reply that holds one goes to the tools path; JSON is never spoken.
- **"Smaller." / "Again." / "Make yourself tiny.":** a bare "smaller", "even bigger", "a bit bigger" right after a size
  change does that change again; "again" now repeats what the model just did too (it repeated an older "make yourself
  bigger" after the model made him tiny). "Make yourself tiny / huge / normal size" are plain commands (smallest,
  biggest, default); a big step from the model (-10) means smallest; at the limit he says "That's as small as I get."
  instead of "Smaller it is." ("make the island tiny" is now the size, not the minimal style; "minimal island" still is.)
- **"No." started a guide:** the model turned "No." into a guide to "it is not" and showed "Create new project", twice.
  A plain no ("no", "nope, that's wrong", "not that one") is never a new request: it closes what he was shown ("My
  mistake. What should I show you?") or says "Alright." (nothing in a game).
- **"Show me where it is."** guided to "it is" and pointed at a Close button. A goal that is only "it", "that", "there"
  is left to the model, which has the conversation.
- **"What term is it?"** (time) got the time plus a line about summoning a ghost; "Show me the time" went to the model.
  The time and the date are read from the clock, no model ("what term is it" included, and in the corrections).
- **"Open Brave." launched an Epic game "through Epic", twice:** since 7 Dec an installed game went first, and an Epic
  title containing "brave" scored as a match. Now an app called exactly that wins unless the game's title is what he
  said (Call of Duty still launches the game). "Opening LGHUB." says "Logitech G HUB".
- **"Close it." after "Open Logitech Hub"** went to the model (10 s): "close it" right after opening an app closes it.
- **"Close everything." took 30 s:** each window was waited for 1.5 s in turn. All are asked at once and waited for
  together (2.5 s at most).
- **In Call of Duty, game chat was answered:** "Where the fuck is he?", "How the fuck we're not?", "Oh, what a fucking
  camper you are." each got "Sir, I'm afraid I don't follow" (the last one the reply to the turn before, word for
  word). In a game, words that ask for nothing on the PC and don't say "Jarvis" aren't answered (plain commands still
  work); "thank you", "no" and remarks get no reply in a game. A conversation reply that repeats his last answer word
  for word is tried once more, then "Sorry, I didn't catch that." Note: if Mouse 5 is also his push-to-talk in the
  game, JARVIS hears every callout.
- **"I can't hear anything from Arctis Nova 7"** in the game after two taps of Mouse 5 (1.8 s and 0.2 s): a turn he
  stops himself within 2.5 s is a tap, not a try, and doesn't count toward the silent-mic notice.
- **The mic opened 40 times in six minutes** after "Thank you." in a conversation. A conversation now ends by itself
  after a minute with nobody talking (`wake_word.conversation_quiet_seconds`, 60; 0 = only "stand by").

Verified (Linux sandbox): build 0 warnings; 311 C# tests passed (4 new, from the phrases in this log).
NOT RUN (needs the owner's PC): "Open Brave" opening Brave; "close everything" speed; "Smaller." after "make yourself
smaller"; a game of Call of Duty with Mouse 5 (game chat ignored, commands still answered); a conversation ending
after a quiet minute.

## 2026-12-09: the smart bubble (bigger, sees the screen, undercover, pops up when you look for him)

Asked for: the mini HUD was too small, didn't move, and sat right next to things. He should see the screen and cover
nothing, stay light on RAM, go undercover when he has to, and pop up saying he's here when he's looked for.
Ideas taken from GitHub: Android's picture-in-picture keep-clear algorithm (stay put while clear, else the nearest
clear spot, else stash at the edge and come back when a spot frees up), the Windows Dynamic Island projects (native,
low footprint), and Emil Kowalski's motion rules (ease-in-out for moving on screen, quick ease-out for in and out,
under ~300 ms for small moves, nothing appears from nothing).
- **Bigger:** resting 80 x 40 on an edge, 56 x 56 in a corner (was 56 x 28 and 40 x 40), times the monitor's DPI
  scaling. `mini_hud.size` (24-72, default 40) and "make yourself bigger / smaller" (8 px a step, kept in
  data\notch.json). "Minimal" is 0.7 of the size.
- **He sees the screen (`mini_hud.smart`, on):** while idle, about once a second, `ScreenEyes` reads three strips of
  his monitor at half size (the top edge and both sides, 70 px deep at 100%) with StretchBlt. His own window is
  excluded from capture, so it's what is under him. `InkMap` turns them into ink (sharp brightness steps: text, icons,
  buttons, lines). `SmartSpot` prices every spot on the rail (both top corners, along the top, down both sides): ink
  under him and in the air round him, +50 on the window in front's minimize/maximize/close buttons, the heat of recent
  clicks within 80 px, a little for distance from home and from where he is; wallpaper with no window counts a quarter.
  He stays while his spot is clear, otherwise glides along the edge (ease-in-out, 240-620 ms) to the cheapest spot,
  and goes home once home is clear. Two looks in a row must agree; never within 4 s of being used, 1.2 s of a move,
  or 15 s of being dragged somewhere. Clicks next to him move him; the pointer passing by or resting on him doesn't
  (the ghost fade still lets clicks through as it passes). `false` keeps the old slide-right-on-the-top-edge.
- **Undercover (`mini_hud.undercover`, on):** when every spot costs more than 7 he shrinks into the edge as a short
  ice-blue line (a small quarter circle in a corner), 75% opaque, click-through, and comes out where a spot drops
  under 4. He comes out while he listens, thinks or talks, and tucks back 3 s after.
- **Found:** pushing the pointer into the edge at his line for 0.45 s, or hunting round the edges (4000 px of pointer
  travel touching 3 edges/corners in 6 s), brings him out with an ice-blue pulse. He says the owner's line ("Don't
  worry, I'm here. What do you want from me? The bigger HUD, the smaller version of me, or were you just looking for
  me? …") the first time in 30 minutes, a short take on it after that, at most every 90 s, never in a game, call, quiet
  or mute. A card shows Open the HUD / Stay small / Hide again (the chips are clickable now), and the mic opens once,
  without a chime, for a spoken answer ("the bigger one", "stay small", "just looking", "go hide"), read in code for a
  minute. "Where are you?", "show yourself", "I can't find you" do the same from anywhere; "go undercover" tucks him in
  for 2 minutes.
- **Light:** no new packages; two reused bitmaps and three ink maps, under 1 MB together; a look takes a few ms and
  only happens while he's idle and shown (never in a game). The frame timer drops from 30 to 15 fps when he's idle and
  still, and to 10 fps tucked in.
- Not done: cards (lists, the found card) still open from where he is; they aren't moved to a clear stretch.

Verified (Linux sandbox): build 0 warnings; 307 C# tests passed (8 new: sizes and DPI, ink from pixels, the spot off
the tabs and off the close button, home again and undercover and back out, clicks vs passing by, pushed and hunted,
the line and the answers, the voice commands).
NOT RUN (needs the owner's PC): everything on screen. To check: (1) the bubble's size on both monitors; (2) with a
maximized Brave, he leaves the tabs for the empty part of the tab strip or a side, never the close button; (3) click
a tab right beside him: he moves off within a second; (4) a page full of text to the edges: he becomes the line;
push the pointer into the top edge at the line and hold: he pops out, says the line, the card's chips work, and
"stay small" by voice is understood; (5) "where are you?" from anywhere; (6) Task Manager: CPU near 0% when idle and
memory about the same as before.

## 2026-12-07 (11:20): pointing from the bubble, clicks in the right window, overheard talk

From the log (09:42 to 11:17):
- "In Brave, show me where it says Final Exam" (heard "Unbrave, …") failed with "point_at failed: '-182' cannot be
  greater than -186": the arrow starts 30 px in from each end of the island, and the small bubble is narrower than
  60 px. It now starts from the middle of a narrow island, and a drawing problem hides the arrow. "Unbrave" is heard
  as "in Brave".
- "Can you click the final exam for bye?": Brave (in front) had no "final exam for bye", so the model tried Claude,
  which he never named. An app he didn't say, when another window is in front, is no longer trusted: the window in
  front is looked in first. And "X for Y" (or "in Y", "on Y", "from Y") is also tried as just "X".
- A 21-second stretch about someone else ("I've sent him a voice note. He responded…"), heard while the conversation
  was open, got an answer. Thirty words or more about someone else that ask him nothing and don't say "Jarvis" are
  now let go without a reply.
- "Focused Cod." is "Focused Call of Duty." (cod.exe), and Logitech G HUB (lghub.exe) has its name.
- "OpenLogitech GitHub." opened github.com/logitech: with the space back it is "Open Logitech G HUB".

Verified (Linux sandbox): build 0 warnings; 299 C# tests passed.
NOT RUN (needs the owner's PC): "show me where it says Final Exam" drawing its arrow from the bubble; "click the
final exam" on the Canvas dashboard in Brave.

## 2026-12-07 (09:45): the Jarvis directory in PowerShell

From the log (09:40):
- "OpenJarvis directly in PowerShell." got "Yes, sir." and nothing. Speech glued "Open" to the name, so no command
  word was heard: a command word glued to a capitalised name ("OpenJarvis", "CloseSteam") gets its space back
  ("OpenAI" and "PlayStation" stay). And a bare "Yes, sir." to something that asks for an action is now checked like
  any other claim: the model is told to call a tool, and if it still doesn't, he says he didn't do it.
- "Open Jarvis directory on PowerShell." tried to focus a PowerShell window that wasn't open. New tool
  `open_terminal`: a new PowerShell window that starts in the folder, found by name like `open_in_vscode` ("Jarvis"
  is his own folder). "Open a terminal in …" uses Windows Terminal (`wt -d`), "command prompt" uses cmd, "PowerShell 7"
  uses pwsh; one that isn't installed falls back to Windows PowerShell. Said either way round: "open the Jarvis
  directory in PowerShell", "open PowerShell in my homework folder".

Verified (Linux sandbox): build 0 warnings; 298 C# tests passed.
NOT RUN (needs the owner's PC): "open the Jarvis directory in PowerShell" opening a window in the Jarvis folder.

## 2026-12-07 (09:30): the island stays the dot, and the 7 Dec log fixes

From the owner: saying his name made the island grow into a card ("Go ahead, I'm listening…"), shrink, grow and
shrink again on every turn. He wants it to stay small and show listening another way than the blue.

What changed:
- The island stays the small dot while he listens, thinks and talks (`mini_hud.show_words`, default off, brings the
  cards back). The dot fills with colour: green while he listens (brighter as you speak), violet breathing while he
  thinks, bright with his voice while he talks, red for a moment when something failed. Lists and guide cards still open.
- From the log:
  - "Like, he's not." (half a sentence) was answered "Done, sir. Brave is open." and handed to the tools, which
    tried to close a tab twice: words that ask for nothing now get "Sorry, I didn't catch that."
  - The same failure said twice in one reply is said once.
  - "Delete the notes that I have." got "I'll delete your notes, sir. One moment." and nothing: promises to delete,
    clear, remove, rename, create, add, install or update count as claims, and there's a note_delete tool (Recycle
    Bin after a yes; all notes is the folder, so a second yes).
  - "In recent, click Math 341…": a name that's neither an app nor an open window is a section of the page in front.
  - "…open Brave and make it on the second monitor…" stopped after the first step: "make/keep/have X on the second
    monitor" is a move.
  - "Done, sir. Go to YouTube tab on Brave.": his own words caught at the start are dropped.
  - "Minimize all everything." minimized one window: now everything.
  - "On the left side for games, scroll up." moved Steam to the other monitor: "for X" is allowed in the side scroll.
  - "What should I play on Steam?" ended with "Sorry, I didn't actually do that": a question the tools path keeps
    claiming actions for is answered as conversation.
  - "Launch Call of Duty" opened a Start entry and no game: an installed game's name goes through its launcher first.

Verified (Linux sandbox): build 0 warnings; 297 C# tests and the HUD checks passed.
NOT RUN (needs the owner's PC): the coloured dot through a talk-mode conversation; deleting notes with two yeses.

## 2026-12-07 (00:30): ghost instead of the magnet, a bigger dot, and hide and seek

From the owner: pushing him aside wasn't right (he ended up in corners and on the sides and still covered things, and
nobody would know to click him from below). Of four ideas (ghost, tuck into the edge, hover delay, park on empty
space) he picked the ghost with the hover delay. The dot was too small to find on the right side. And a trick: now
and then he hides, and when he's hunted for he pops out and says something sassy, staying the small dot.

What changed:
- The magnet push is gone. The ghost: idle, with the pointer within 36 px of him, he fades to 12 % and clicks go
  through him to the tab or button underneath. Resting the pointer on him for 0.45 s wakes him: solid and clickable
  until the pointer leaves. He never moves for the pointer. The pointer is read from Windows each frame, so there's no
  flicker from mouse-enter and mouse-leave messages.
- The dot is bigger: a 56 x 28 half circle, 40 px in a corner, with a bigger ring.
- Hide and seek (only when sassy, not muted or quiet, not gaming): every 25 to 60 minutes, while he's idle and the
  owner is using the PC, he fades out and slips to another corner, side or end of the top edge of his monitor. The
  pointer coming within 130 px of him, or darting over 4500 px in 6 s, finds him; after 3 minutes he comes out on his
  own. He fades in there and says a line ("Relax, sir. I'm not playing hide and seek. Okay, I was."), the island
  staying the dot, then glides home. Called for while hidden, he's straight back home without a word.

Verified (Linux sandbox): build 0 warnings; 296 C# tests and the HUD checks passed.
NOT RUN (needs the owner's PC): the ghost over Brave's tabs and waking him with a rest; a game of hide and seek.

## 2026-12-07 (00:10): the corner bubble, and the magnet

From the owner (with a photo): the mini HUD bent round the top-right corner left a gap between him and the screen's
edge, and the bent text looked wrong. He also stopped moving out of the way while the owner worked (he had been put in
the corner, and "move aside" was off for a side or corner). Five designs went on a design canvas; the owner picked the
corner bubble, and asked that he push away from the pointer like a magnet.

What changed:
- Nothing is bent any more. Resting he's a half circle on the top edge or a side, and a quarter circle that fills a
  top corner, flush against both edges. The pill, a card and the open notch hang flat from the edge or corner he's on,
  square where they meet it and round elsewhere, text level. Let go in a corner, he stays in it (and comes back there).
- The magnet: idle (nothing said, nothing open, not under the pointer), the pointer coming close beside him along his
  edge pushes him along it, away from the pointer (or the other way when there's no room); from a corner, down the side
  or along the top. Coming at him from inside the screen doesn't push him, so he can still be clicked. He stays where
  he was pushed for 20 s before "move aside" may take him home. `Island.Magnet` turns it off.

Then (00:07), after the update: he still looked like a wide bar, not the dot (resting, he showed the Wi-Fi and
Bluetooth line, or the song, as a pill), and his moves aside were slow and came in little steps (a slow lively slide,
80 px a push, one push every 0.7 s). Now he rests as the small bubble (a 44 x 22 half circle; 32 px in a corner) with
music as moving bars inside it; only a memo being recorded widens him. The magnet sends him 200 px clear of the
pointer in one quick move (about a fifth of a second, fast off the mark, soft landing, no lean back), and re-aims
smoothly if the pointer follows. The slide aside for windows is quicker too (0.3 to 0.76 s).

Verified (Linux sandbox): build 0 warnings; 295 C# tests and the HUD checks passed.
NOT RUN (needs the owner's PC): how the bubble looks on the top edge, in both top corners and on the sides of both
monitors; the magnet beside Brave's tabs; clicking him from below.

## 2026-12-06 (23:30): MobaXterm, a silent mic, and the rest of the 5 and 6 Dec logs

From the log:
- MobaXterm opened, but no tool could find its window ("No open window matches MOBA XTERM", and the open-apps list
  left it out). Speech heard it as "MOBA extern" and "mobilex term"; the voice read it as "mob ax term" or M-O-B-A.
- Mouse 5 pressed eight times in a row into a mic sending nothing (Windows default microphone); only an error sound.
- "Open Notbird", "open note bad", "open Not Add" (Notepad), "OpenGG" (SteelSeries GG) all failed; "OpenGG" went to
  the model, which read its own note out loud ("Don't open a website or any other app for this…").
- After "close everything", "And Brave hit close all" and "in Brave, show me where it says close all" found nothing
  (it looked for "it says close all", and only in Brave's main window, not the dialog).
- "In Braves, scroll down" took 27 s through the model.
- "Move it to the second, first monitor" did both.
- "Open Steam and click the first profile" with Steam signed in: no profile picker, and an unclear answer.
- The app and game lists were read twice at startup.

What changed:
- Windows owned by a hidden or zero-size helper (Delphi's TApplication, as in MobaXterm) count as app windows; the
  zero-size helper itself doesn't. Portable MobaXterm (MobaXterm_Personal_xx.exe) is "MobaXterm".
- Speech fixes and Whisper's vocabulary have MobaXterm, Notepad and SteelSeries GG; app-name aliases cover the
  mishearings; Kokoro says MobaXterm as "mo ba ex term".
- Two silent turns in a row that he started himself: he's told which mic is silent and which real mic to pick
  (once in ten minutes).
- A failure read out to him drops the notes meant for the model, and "he/Sir" becomes "you".
- "Hit" works like "click"; "in Brave(s), …" sets Brave; "where it says X" looks for X; an app's open dialog is
  searched first.
- "the second, first monitor" keeps the last pick.
- Steam with no profile picker: says it's probably signed in already.

Then, after the update (23:26–23:29): MobaXterm opened, moved, went side by side with Claude and swapped. Still wrong:
- "Close Claude, I mean MobaXterm" closed both (a correction of just the name wasn't read as one).
- "Paste to PowerShell" with text copied looked for a screenshot.
- "Put them side by side" got an answer with nothing done.
Fixed: "<verb> X, I mean Y" is "<verb> Y"; "paste to X" pastes the copied text there (Control V) unless an image is
copied or a screenshot is asked for; "put them side by side" and "side by side again" use the last pair (or the two
windows in front); "switch positions" swaps them.

Then (23:37), from the owner: "paste to PowerShell" and "hit enter in PowerShell" pulled PowerShell to the front and
took his focus. Now keys and text for PowerShell, Command Prompt and Windows Terminal go straight into the shell's
console input (AttachConsole + WriteConsoleInput; in Windows Terminal, the tab whose title the window shows). Nothing
is brought forward and no keystroke or mouse move is made. Anything else (or an administrator console, which refuses
it) is brought forward only for the keys, and the window he was in goes back in front. "Hit enter to PowerShell"
names PowerShell; in "paste it in PowerShell and hit enter", the Enter goes to PowerShell too.

Verified (Linux sandbox): build 0 warnings; 293 C# tests and the HUD checks passed. PowerShell checks not rerun
(no script changed).
NOT RUN (needs the owner's PC): "paste to PowerShell" and "hit enter in PowerShell" while another app is in front
(PowerShell in Windows Terminal and in a classic console), focus MobaXterm, "in Brave, hit close all" on
Brave's close-all dialog, the silent-mic notice.

## 2026-12-05 (03:30): a folder in VS Code, and the rest of the 5 Dec log

From the log:
- "In VS Code, open the Directly Minecraft" (directory heard as "directly") pressed a control named that and failed;
  "open Minecraft directory and VS Code" just opened VS Code's empty window.
- "Open YouTube. I mean, open WhatsApp." tried both.
- "What I'm focused right now on." was claimed twice with no tool.
- "Paste their screenshot to ChatGPT and send it" also typed those very words into ChatGPT and sent them.
- In a game (Minecraft), speech-to-text and the voice were unloaded after every answer and loaded again for the next.

What changed:
- `open_in_vscode` (and a quick command for "open the X directory/folder/project in VS Code", "in VS Code, open …"):
  finds the folder by name (Desktop, Documents, source\repos, home, Downloads, AppData; "Minecraft" finds
  .minecraft; one level down on the Desktop and in Documents) and opens it with VS Code's own command
  (bin\code.cmd, -r into an empty Welcome window), else Code.exe with the folder.
- "I mean" / "I meant" / "no wait": only what comes after is the request.
- `front_window` answers "what am I focused on", "what app am I using", "what's in front" from Windows.
- type_in_page refuses text that is the request itself.
- In a game, speech-to-text and the voice stay 90 s after he last talked, then unload.

Verified (Linux sandbox): build 0 warnings; 287 C# tests, HUD checks and 136 PowerShell checks passed.
NOT RUN (needs the owner's PC): "open the Minecraft directory in VS Code" with VS Code closed and open.

## 2026-12-04 (23:59): JARVIS codes, and fixes himself

What changed:
- "Fix yourself" / "what's wrong with you" / "find your bugs": he reads today's and yesterday's logs (failed tools,
  crashes, failed turns, claims without a tool, empty vision answers, quick commands that missed) and his health
  check, and opens a box of its own (box.html, a small Edge app window) listing them, with tick boxes and three
  choices: fix them himself, send them to Claude, send them to Codex. Answer by voice or click.
- Himself: his local model reads the code around each problem and proposes search-and-replace changes, shown in
  the box. Only files in src, tests, hud or scripts; the text must match exactly once. "Apply it" applies them, then
  builds in Debug (the running Release exe isn't locked) and runs the tests; anything failing puts the code back.
- Claude / Codex (Salem's choice per request, so the local-first rule holds): `claude -p ... --permission-mode
  acceptEdits` with only Read/Edit/Write/Glob/Grep and dotnet build/run/test and git status/diff allowed, or
  `codex exec --sandbox workspace-write -`, run in the Jarvis folder with the task on stdin (rules: AGENTS.md,
  Debug build, tests, no commits, no settings, hands-off untouched). Output streams into the box; then JARVIS
  builds and tests their change himself and reports. Nothing is committed; "Restart JARVIS with it" rebuilds.
- "Write me a Python script that …": his model writes it into a new file (never overwriting) in the folder he
  names, else the folder open in VS Code, else Documents\JARVIS Code, and opens it in VS Code (Notepad without
  VS Code; never run).

Verified (Linux sandbox): build 0 warnings; 286 C# tests, HUD checks, 136 PowerShell checks passed; the box page
rendered in jsdom (issues, tick boxes, proposal diff, buttons; text never treated as markup).
NOT RUN (needs the owner's PC): the box window, a self-fix applied and built, a real Claude Code and Codex run
(needs the claude / codex command installed and signed in), and a script written and opened in VS Code.

## 2026-12-04 (22:25): Mouse 5 quiet in Call of Duty

From the log (21:27): "play Call of Duty" put JARVIS hands off (Call of Duty has an anti-cheat), which on purpose
stops reading Mouse 5, the mic and the shortcuts until the game closes; that's what keeps the game able to go
online (30 Nov). It was only written in the log, so the silent button looked broken.

What changed (the hands-off itself is unchanged):
- "Launching Call of Duty through Steam" now adds that he's hands off until it closes and Mouse 5 and the mic are off.
- A notification says the same when hands off starts; when the game closes, a notification and one short line say
  he's back.

Verified (Linux sandbox): build 0 warnings; 283 C# tests, HUD checks and 136 PowerShell checks passed.
NOT RUN (needs the owner's PC): play Call of Duty, hear the hands-off line, close it, hear "I'm back".

## 2026-12-04 (21:30): JARVIS updates himself, like an app

What changed:
- Every copy looks for updates in the background (`updates.check`, on by default): a Git copy fetches every half
  hour; a ZIP or portable copy checks GitHub's latest published release every ten minutes.
- An update is offered once: a notification by the clock ("Click here to install it, or say update yourself") and
  one spoken line, never in a game, muted, quiet or mid-request (then it waits for a later check).
- Clicking the notification, saying "update yourself" or the HUD's Update button installs it. Git copy: pull and
  rebuild (`scripts\update.ps1`). ZIP copy: the release's portable (or source) ZIP is downloaded only from this
  repository's release, checked against `SHA256SUMS.txt`, then `scripts\update-from-zip.ps1 -WaitPid -Restart`
  waits for JARVIS to close, keeps settings, models and data, copies the files in and starts the new JARVIS.
- Version 3.2.0.

For ZIP users to get it, the owner publishes a release: push, then `git tag v3.2.0` and `git push origin v3.2.0`;
GitHub Actions builds the ZIPs and SHA256SUMS.txt into a draft release; publish the draft. Copies older than 3.2.0
are told about it but don't have the installer yet, so that one update is by hand; after that it's automatic.

Verified (Linux sandbox): `dotnet build` 0 warnings, 0 errors. Tests: 282 C# passed; HUD welcome checks passed;
136 PowerShell checks passed (including update-from-zip with -WaitPid and -Restart, dry run).
NOT RUN (needs the owner's PC): the notification and its click, a real git pull update, and a real release download
and install (needs a published v3.2.0 release).

## 2026-12-04: screen answers, WeBWorK fill and drag, the island moves aside, talk to stop work

From the 30 Nov to 4 Dec logs and Salem's requests:
- Screen questions: "look at the screen and answer" reads the question with the vision model, speaks the answer and
  shows every answer on its own row in the island (sticky until "thank you"; shows again on hover). "Show me" points
  at it; clicking what he points at closes the guide.
- WeBWorK: "put the right answer in" finds the answer boxes in the pixels, solves from a close-up (the chat model
  thinks), clicks, replaces an old answer and pastes, then checks each box changed. Never submits.
- Drag and drop: the empty targets are found in the pixels; the model only says which label goes in which numbered
  target; each label is dragged there and counted only when it lands inside.
- The island never crosses monitors when dragged; it bends round the corner. Over a window he slides right along the
  top (over a maximized window to the right end, short of its close buttons) with a lively slide, on every monitor.
- Talking while he works stops the work and listens (in a conversation); "Jarvis" or the key does too.
- Log fixes: "in Brave" scrolls Brave; Steam scrolls with the wheel; "center it" really centers; claims without a tool
  are caught; "checkbox near X"; a name's position counts only things with that name; undo of a maximized move;
  "wait, just wait" does nothing; "open library" opens Steam's library; Steam's profiles after opening it.

Note: AGENTS.md hard limit 1 (no synthetic input) no longer matches what JARVIS does: typing answers, clicking,
dragging and the wheel use SendInput, at Salem's request. The owner should update that rule.

Verified (Linux sandbox): `dotnet build` 0 warnings, 0 errors. Tests: 281 C# passed; HUD welcome checks passed;
135 PowerShell setup checks passed.
NOT RUN (needs the owner's PC): every live Windows check above (screen answers, WeBWorK fill and drag in Brave, the
island's slide on both monitors, talking over him while he works).

## 2026-11-30 (03:11): stuck "thinking" while Battlefield 6 ran

From the log: "Actually no, play Battlefield 6" launched the game, and hands off started at the same moment
(03:01:56). Hands off stopped the current turn, the one that had launched the game, just as it finished. A stopped
turn returned without its "done" step, and no newer turn followed, so `_busy` stayed true: "thinking" until restart.
At 03:09 two typed requests from the HUD were refused with only a log line, so the HUD got no answer either.

What changed:
- A stopped turn that no newer turn replaced ends properly (`EndCancelledTurn`): he's ready again.
- Hands off no longer stops the turn that launched the game; its reply still comes.
- A request during hands off gets an answer on screen (HUD last turn, tray): "I'm hands off while Battlefield runs ...".
- Safety net: a turn still running after 3 minutes is stopped, with a log line, so "thinking" can't last forever.

Verified (Linux sandbox): `dotnet build` 0 warnings, 0 errors. Tests: 260 passed.
NOT RUN (needs the owner's PC): "play Battlefield 6", then open the HUD: he shows ready (not thinking), and a typed
request shows the hands-off answer. After the game closes, push-to-talk works again.

## 2026-11-30 (02:16): Brave isn't the default for everything

From the log (02:13-02:15), with Brave closed and JARVIS-say-my-name.mp4 playing in Windows Media Player:
- "Play the video jarvis-say" → the model opened jarvis-say.com (brave_new_tab), which failed: Brave wasn't open.
  The site guard let it through because "jarvis-say.com" looks like an address, though Salem never said one.
- "Pause" (he hears it as "Boz") → the youtube tool, Brave-only → "Brave's JARVIS extension isn't connected".
- "What is playing" → "Nothing's playing": Windows Media Player doesn't report to Windows' media list.
- Any sentence with "play", "video" or "search" gave the model only Brave and website tools.

What changed:
- `play_file` (and a quick command): "play the video JARVIS say", "open the video called …", "play … video on my
  desktop" find a video or song by words from its name on the Desktop, Videos, Downloads, Music (and one folder
  down) and open it in its own player (`MediaFiles`, tested). Never a game, never a website; "on YouTube" is YouTube.
- Pause/play go to what's playing: the YouTube tab when Brave has one; otherwise something Windows reports
  (media key), otherwise an open player window (Windows Media Player, Media Player, VLC, MPC, PotPlayer, mpv, …)
  gets its own Play or Pause command (WM_APPCOMMAND to that window, no key pressed).
- "What's playing" names the open player when Windows reports nothing.
- Site guard: a site opens only when he asked for the web, named a site JARVIS knows, said an address, or a browser
  is in front. Otherwise a file on the PC with that name is played, or the name is pressed in the app in front.
  Trade-off: an unknown site by name alone ("open Hulu") now needs "website" or the address.
- `brave_new_tab` with Brave closed opens the site in the default browser instead of failing.
- Tool selection: "play", "video", "song", "desktop" bring `play_file` and `now_playing` to the model.

Verified (Linux sandbox): `dotnet build` 0 warnings, 0 errors. Tests: 260 passed.

NOT RUN (needs the owner's PC): with Brave closed, say "play the video JARVIS say" (it opens in its player),
"pause" and "play" (Windows Media Player pauses and plays), "what's playing".

## 2026-11-30 (later): Call of Duty stuck at "Connecting to online services" while JARVIS runs

Salem: with JARVIS running, Call of Duty never got past "Connecting to online services"; with JARVIS closed it
connected at once. Ricochet (its kernel anti-cheat) quietly refuses to go online when a program it doesn't trust
reaches into the PC (players report the same with reWASD and Spybot). What JARVIS did to the game:
- Every 5 seconds, even while gaming, the frozen-app alert went through every window, the game's included:
  OpenProcess on its process to read the name, then IsHungAppWindow on its window.
- The game watcher and every window list (the island looks at windows every 1.2 s) opened each program
  (OpenProcess) to read its path, Call of Duty's processes included.
- Raw Input (Mouse 5, with INPUTSINK), global shortcuts and the clipboard listener stayed on during the game.

What changed:
- `ProcessNames`: a program's path comes from Windows' process list (NtQuerySystemInformation,
  SystemProcessIdInformation), with no process opened. Used by the game watcher and every window list.
  `\Device\HarddiskVolumeN\...` paths become drive paths (`DevicePaths`, tested). Startup logs a self-check line:
  `Process names: read from Windows' process list; ...`, or a warning if the lookup misreads JARVIS himself.
- Alerts and watches don't run at all while gaming.
- Hands off (`gaming.hands_off`, on by default; `gaming.hands_off_games` list, plus any game with an
  Easy Anti-Cheat or BattlEye folder): JARVIS lets go of Raw Input (RIDEV_REMOVE), the shortcuts, the clipboard
  listener, the mic and the wake word, hides the island (no window reading), and starts no request, typed or spoken,
  until the game closes. "Play Call of Duty" goes hands off the moment it launches, before the anti-cheat starts
  (3 minutes to see the game, then back to normal if it never started). Log lines: `Hands off: ...` and
  `Hands off over (... closed)`.
- Profiles: only a tile whose name says account/profile/user ("Add Account") marks a profile row; a bare "+" or
  "New" doesn't. With no app named, profiles are looked for in the window in front and launchers only, with a second
  look 1.5 s later. (The first "open the first profile" at 01:38 pressed a chat in Claude's list.)

Verified (Linux sandbox): `dotnet build` 0 warnings, 0 errors. Tests: 258 passed.

NOT RUN (needs the owner's PC):
- Call of Duty with JARVIS running. How to check: `scripts\run.ps1` (or "update yourself"), check the log has the
  `Process names: read from Windows' process list` line, then say "play Call of Duty" (or start it from Steam).
  The log should show `Hands off: Call of Duty ...`, and the game should get past "Connecting to online services".
  After closing the game, `Hands off over` and Mouse 5 works again.
- If it still won't connect with JARVIS hands off, the next suspect is JARVIS's own process being there at all
  (unsigned exe); send the log lines from the launch.

## 2026-11-30: Steam profiles by place and by name; no more websites for names

From the log of 2026-11-30 00:52 (Steam's "Who's playing?" screen):
- "Click / show me the first profile" and "show me the last profile" all landed on "Add Account" (the + tile).
  Two causes: the model dropped "first"/"last" (it passed just "Profile"), and the stand-in word "Account"
  matched "Add Account" loosely.
- "Open Dr. Lee profile" opened https://dr.man/ in the browser ("Dr. Lee" was read as an address), and
  "open Ryan_Abbot profile" (speech for Ryan_Abbott1) became a Google search. The log even said
  "q=Sir_Abbot": the owner-name fill rewrote "Salem" inside his own data.

What changed:
- New `Positions` (Jarvis.Core/Screen): "first", "2nd", "last", "second to last", "number 3", "leftmost".
  For profiles and accounts it finds the "Add Account" (+) tile and counts the tiles laid out like it, before it,
  left to right then row by row. The + is never a profile: the last profile is the one just before it.
  Tabs, buttons, links and list items are counted by kind; anything else by the biggest set of same-size tiles.
- `point_at` and `click_control` take a `position`. If the model leaves it out, his own words are read for it
  ("click the first profile" with thing "Profile" → first).
- Quick commands (no model): "show me the first profile on Steam", "click the last account", "open the second
  to last profile", "open Dr. Lee profile", "log into Ryan_Abbott1's account". A miss says the names that are
  there ("The profiles there are: …") instead of handing it to the model.
- A misheard profile name: the clearly closest profile is pointed at (not pressed, it signs in) with
  "Did you mean …? Say do it and I'll open it."
- Stand-in names ("Account", "Avatar" for "profile") must match a whole name now, never part of one.
  "The plus" / "add account" points at the + tile.
- Site guard: `open_website` / `brave_new_tab` with a name that isn't a known site or a real address, while a
  desktop app is in front and he said nothing about the web, looks for the name in that app (and presses it)
  instead of opening the browser. "Dr. Lee" is no longer an address (a full stop then a space is a name).
- `Owner.Fill` only swaps the placeholder where it stands as a word, never inside a name, file or link.
- Every pick is logged: `Position pick in Steam: first profile → "…"; 6 profiles (…), left to right: …`.

Verified (Linux sandbox):
- `dotnet build`: 0 warnings, 0 errors. Tests: 255 passed (11 new: positions on a Steam-like row, a wrapped grid,
  a small + tile, name labels only; misheard names; quick commands; the site guard's address check; owner fill).

NOT RUN (needs the owner's PC):
- The real Steam "Who's playing?" screen. How Steam's window reports its tiles to Windows is a guess from
  the log (the + shows up as link "Add Account"). How to check: `scripts\run.ps1`, open Steam to the profile
  screen, then say "show me the first profile", "show me the last profile", "open Dr. Lee profile",
  "click the first profile". If a pick is wrong, send the `Position pick in Steam:` log lines: they list
  every tile he counted, in order.

## 2026-11-29: Graphite & Ice redesign

What changed:
- The island: a ring core replaces the eyes (breathes when ready, fills with the mic level when listening,
  an orbiting violet arc while working, a waveform while speaking, a check when done, a warning on a problem).
  New palette, a quiet graphite edge while idle, cards with the core on the left and the words beside it.
- The idle pill shows Bluetooth (first device, or on/off) and the network (Wi-Fi name or "Ethernet").
- The opened notch: icon tabs in their own row instead of dots, no hover-switching, no hidden arrows.
  New Connections page: network and Bluetooth tiles, a working Bluetooth switch, a row per connected device.
- On the bottom screen edge the notch rises from that edge instead of keeping the top shape.
- Connections are read without PowerShell: adapters from .NET (wired PCs show "Ethernet"), connected
  Bluetooth devices from SetupAPI, radios from Windows' radio list. Failures and changes are logged
  as `Connections:` lines; nothing fails silently any more.
- The HUD: a sidebar app (Home, Voice & mic, Brain, Answers, Memory, Shortcuts & phrases, Desktop & games,
  Updates, About & logs). Home has the core, status chips, Type to JARVIS, and cards for the PC,
  connections (with the Bluetooth switch), mode, windows, last turn, timers, Brave tabs, sound and launch.
  A save bar appears only when a setting changed. New endpoints: `links` in `/api/state`, `POST /api/bluetooth`.

Verified (Linux sandbox):
- `dotnet build`: 0 warnings, 0 errors. Tests: 244 passed.
- The HUD pages rendered in headless Chrome against a stand-in API with sample data: Home, Voice & mic,
  Brain, Shortcuts & phrases, Desktop & games. Every element the script looks up exists; no duplicate ids.

NOT RUN (needs the owner's PC):
- The island's new drawing (ring core, pill, notch tabs, Connections page, bottom-edge shape).
- The Connections reading on real hardware (Ethernet, the Example Headset 7, the Bluetooth switch).
- The HUD against the real JARVIS API.
- How to check: say "update yourself" (or `scripts\run.ps1`), leave him idle for a few seconds, click him,
  open the Connections tab, then open the HUD (double-click him). Send the `Connections:` log lines if
  anything reads wrong.

Not done yet:
- A vertical pill for the left and right edges (he sits there with the normal rounded shape).
