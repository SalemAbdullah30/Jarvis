# Changelog

## Unreleased

- **"Hey Jarvis" in the room:** the server's microphone waits for the wake word (openWakeWord, on the processor), then it's a conversation without repeating it. Echo and noise are taken
  out, talking over him stops him, and an unplugged microphone comes back by itself. His voice comes out of the TV or the speaker you choose. Settings: the dashboard, `jarvis mic`, or the app
  (`/phone/audio`). Guide: `docs/LINUX_SERVER.md`, "The room microphone and the wake word".
- **JARVIS shows you pictures:** "take a photo of my desk and show it to me on the TV", "show both cameras side by side", "send my screen to my phone". On the TV in a window of its
  own (Esc closes it), or for the app, which fetches them over Tailscale. Kept in memory for a quarter of an hour, never on disk.
- **Live vision:** "keep looking at me", "watch my desk", "did you see what I just did?", "stop looking". Movement is noticed without a model; it ends by itself after ten minutes.
- **Requests in your own words about files, the browser and pictures** ("I need somewhere to keep my physics notes"): the model picks from a fixed list of tools, only with words you said, and each step is
  checked like any order. The app can see each step's outcome and what he's doing now. After a step that failed, "it" is left alone.
- **Files by description and by pointing:** "the PDF I downloaded yesterday", "put this document inside that folder", "the second one"; and several things in one sentence.
- **The browser page:** "play the first video", "close the YouTube tab", "what tabs are open?", private windows, zoom. Web pages can be read and clicked by name.
- **Sound output, settings pages and the screen lock** by voice.
- **JARVIS understands what you ask of the cameras in your own words,** English or Arabic, several steps in a sentence, and follow-ups: "what about now?", "what changed?",
  "am I still doing that?", "switch back". Every answer comes from a frame taken after the question; what he saw earlier is a memory of its own, told with its time.
- **JARVIS can see, when you ask:** "what am I holding?", "what's on my desk?", "can you read this?", "can you see me?", "switch cameras". Two webcams on the
  home server, one picture per question, looked at by a local model and kept nowhere. Status and previews on the dashboard, and a camera client for the main PC
  over Tailscale. Guide: `docs/LINUX_SERVER.md`, "Cameras".
- **Wider control of the Ubuntu desktop:** moving, sizing and arranging windows, saved layouts, workspaces, "put everything back the way it
  was", clicking and dragging by name, reading the screen, browser tabs and pages, clipboard, files in the home folder (trash only, after a
  yes), common orders in Arabic, and "stop" as an emergency stop. Guide: `docs/LINUX_SERVER.md`; other computers later: `docs/DEVICE_AGENTS.md`.
- **`scripts/linux/deploy.sh`** installs this checkout on the server with a backup, and goes back by itself if it doesn't start.
- **JARVIS can look into and restart what you approve on your servers:** "show me the logs of wcs-web", "restart it", "undo that". Each machine keeps its
  own list of what's approved, changes need a yes to that exact action, and the result is checked. Guide: `docs/LINUX_SERVER.md`.
- **The model no longer has a way to propose terminal commands** on the server. "Run the command …", said by you, still asks and runs.
- **First answers after a pause are quick:** the model is loaded and has read its instructions by the time the app is open.
- **The home server watches his machines** and tells his iPhone when something important goes wrong, why, and what he'd do,
  and when it's over. "What happened?", "why is the swap so high?", "maintenance on Server One for two hours".
  Notifications are Web Push, encrypted for the phone; settings in `config/watch.example.json`.
- **An answer always belongs to the request it's for** on the phone, replies read out in the room hold nothing up, and
  "how is the server?" is answered in one sentence ("tell me more" gives the rest).
- **The home server remembers:** "remember that my PC is upstairs", "what do you remember about my PC?" and "forget about
  my PC" work without the model, are kept in `/opt/jarvis/data/memory.json`, and are given to the model with a request
  they bear on. "Forget everything" asks first. Passwords, keys and card numbers are refused, as on the PC.
- **A dashboard for the home server:** `http://SERVER:47830/` shows how JARVIS and the server are doing. Read-only, home
  network (and Tailscale) only, and never what was heard or said.
- **JARVIS on a small server of its own:** `scripts/linux/setup-standalone.sh` installs Ollama with a small model
  (`qwen3:1.7b`) and light settings. The installer now uses the model named in `server.json`.
- **JARVIS controls the Ubuntu server's desktop:** "close this", "open Firefox", "switch to Jellyfin", "make it full
  screen", "pause", "volume up", "type …", "press F11", "what's open?", and any terminal command after he asks "Shall
  I run …?" and you say yes. Docker containers checked on request. Works with GNOME's Wayland through a small GNOME
  extension and a helper that runs as you; log out and back in once after installing.
- **JARVIS on a home server (Linux):** one command installs JARVIS on an Ubuntu server (`scripts/install-linux.sh`). It
  runs around the clock with a mic and speaker in the room and **no wake word**: requests said to him are answered,
  talk between people is ignored, and he goes quiet again after doing something. "Jarvis, turn on my PC" wakes the PC
  (Wake-on-LAN); things to do on the PC are passed to the JARVIS there, and if the PC is off he offers to turn it on
  first. Once you record your voice (`jarvis enroll`), guests and the TV can't give orders. The iPhone app can pair
  with the server too. Guide: `docs/LINUX_SERVER.md`.
- **The server as the PC's brain:** pair the PC with `scripts\pair-server.ps1` and its model and speech-to-text run on
  the server, so nothing loads on the PC while you play. Home network or Tailscale only; every request is signed.
  Without a pairing nothing changes.
- **JARVIS Mobile (test build):** a second iPhone app that controls the iPhone itself. Press the Action Button (or
  Back Tap, or "Hey Siri, talk to JARVIS") and talk: he opens apps, writes WhatsApp and text messages ready to send,
  copies text to paste anywhere, sets, stops and deletes alarms and timers (real AlarmKit alarms), reads, adds and
  deletes calendar events, adds reminders, calls contacts, and turns the flashlight on. Apple's on-device model
  understands free-form requests (iPhone 15 Pro or newer, iOS 26); set phrases work without it. Unsigned .ipa on the
  "mobile" pre-release: see `ios-mobile/README.md`.
- The PC-remote iPhone app is now called **JARVIS PC** on the home screen, so the two apps are easy to tell apart.
- **JARVIS for iPhone (test build):** hold the ring on your iPhone and talk (or type); JARVIS on your PC does it, and
  his answer shows on the phone and is read out. Home Wi-Fi only. Pair with a 6-digit code from the PC (Voice & mic >
  iPhone app); every request is signed with the phone's secret. The phone link is off until you turn it on. The app is
  an unsigned .ipa for ESign, Sideloadly, AltStore or Xcode: see `ios/README.md`.
- **README with pictures:** install in 3 steps, real screenshots of his window, what to say and what to do when
  something doesn't work.

## 3.3.1 (2026-12-11)

- **There is a download now:** the release is published by itself when a version is tagged, with **JARVIS.zip**, so
  https://github.com/SalemAbdullah30/Jarvis/releases/latest/download/JARVIS.zip works. Before, releases were only
  drafts and the 3.3.0 package step failed, so friends had to use the source code.
- **JARVIS shows himself:** the first start, and every start from Start JARVIS.cmd or Setup, opens his window (the
  HUD) with the welcome, instead of hiding in the tray. Starting with Windows still goes straight to the tray.
- **Start JARVIS.cmd finishes a half-done setup:** it checks for Ollama and the AI model, the Visual C++ runtime,
  every voice file, and (source copy) the build; if anything is missing it lists it and runs the setup.
- **Setup installs Ollama even without winget**, from ollama.com's own installer.
- **The mic meter moves even when "Jarvis" can't listen**, so a working mic no longer looks broken; the health check
  and the log say where the mini HUD is, and when it's hidden.
- **A README anyone can follow:** install in 3 steps, how to use him, and what to do when something doesn't work.

## 3.3.0 (2026-12-11)

- **One download, named JARVIS:** friends download `JARVIS.zip` from
  https://github.com/SalemAbdullah30/Jarvis/releases/latest/download/JARVIS.zip (always the newest), extract it to a
  `JARVIS` folder and double-click **Setup JARVIS.cmd**. Setup asks one question ("install everything JARVIS
  needs?") instead of one per step, starts Ollama by itself, and installs the Microsoft Visual C++ runtime when it's
  missing (without it the "Jarvis" wake word never starts and only push-to-talk works).
- **The voice files install by themselves:** sherpa-onnx changed the voiceprint file on GitHub, so its checksum
  failed and setup stopped there. The new file is cut back to the checked one and kept. Setup checks every speech
  and voice file (not just two), keeps going when an extra one fails, and **Start JARVIS.cmd** asks to download
  whatever is missing before JARVIS starts.
- **When "Jarvis" can't work on a PC, he says why at startup** (Smart App Control blocking the voice engine, the
  Visual C++ runtime missing, or Windows' own reason) instead of the check saying all is fine.
- **Smart App Control:** the build no longer stops at the tests on PCs that block unsigned programs.
- Everything from Salem's PC since 3.2.1: the bubble you can place and move, YouTube and named tabs, boxes found by
  the words next to them (by voice too), reading which boxes aren't ticked, timers, volume, and the fixes below.

## 3.2.0 (2026-12-04)

- **Fix yourself:** JARVIS reads his own logs and health check, shows the problems in a box, and fixes them himself
  (you see the change first; built and tested, undone if it fails) or hands them to Claude Code or Codex.
- **Writes code:** "write me a script that …" saves a new file in the folder you name (or your VS Code project) and
  opens it in VS Code.
- **Updates itself, like an app:** when there's an update, a notification by the clock says so and JARVIS says it
  once ("I think I have an update. Just say update yourself"). Click the notification or say "update yourself":
  a Git copy pulls and rebuilds; a ZIP or portable copy downloads the release ZIP, checks it against
  `SHA256SUMS.txt`, keeps your settings, models and data, and restarts. Nothing installs without your click or word.
- **Screen answers:** "look at the screen and answer" speaks the answer and lists every answer in the island; "show
  me" points at it.
- **WeBWorK:** "put the right answer in" types the answers into the boxes (never submits) and checks each went in.
- **Drag and drop:** labels are dragged onto the right targets, and each is checked.
- **Island:** bends round the corner instead of crossing monitors; slides right out of the way on every monitor.
- **Interrupt:** talking while he works stops the work and listens.
- **MobaXterm:** JARVIS now sees its window (it hangs under a hidden helper window, like other Delphi apps), hears
  "MOBA extern" and "mobilex term" as MobaXterm, and says it right.
- **New mini HUD, the corner bubble:** a half circle on the edge and a quarter circle that fills a corner, flush
  against it (no more bending round the corner and no gap). Idle, he fades almost away when your pointer comes near
  and clicks go through him; rest the pointer on him for half a second to use him. Now and then he plays hide and seek.
- **The island stays small:** no more growing into a card and back on every turn; the dot turns green while he
  listens, violet while he thinks and bright while he talks (`mini_hud.show_words` brings the cards back).
- **Keys without taking your focus:** "paste to PowerShell", "hit enter in PowerShell" go straight into the
  console; PowerShell, Command Prompt and Windows Terminal stay where they are and you keep typing where you were.
- **A terminal in a folder:** "open the Jarvis directory in PowerShell" (or a terminal, or Command Prompt) opens a
  new window already in that folder.
- **The smart bubble (9 Dec):** bigger (80 x 40, scaled for each monitor; "make yourself bigger / smaller"). He
  looks along the screen's edges and sits where he covers nothing: no text, icons or buttons under him, never a
  window's close button, away from where you click; home again once it's clear. When nowhere is clear he goes
  undercover as a thin line in the edge that clicks go through. Push the pointer into the edge at his line, look
  around the screen for him, talk to him or ask "where are you?" and he pops out, says he's here, and offers the big
  HUD, staying small, or hiding again. `mini_hud.size`, `mini_hud.smart`, `mini_hud.undercover`.
- **9 Dec log fixes:** a tool call the model writes out as text is made, never read aloud; "smaller", "again" and
  "make yourself tiny" do what they say; "no" closes what he showed instead of starting something new; the time and
  date come from the clock; "open Brave" opens Brave (not an Epic game); "close it" closes the app just opened;
  "close everything" takes seconds, not 30; game chat in a game isn't answered; a quiet conversation ends after a
  minute.
- **9 Dec (afternoon) log fixes:** "X or Y I mean" takes Y; "close this" in Brave closes the tab, not Brave;
  "in Steam / Steam on the left side, scroll up" scrolls Steam's list and never moves the window; "I didn't say that"
  puts back the last change; "I didn't see" shows it again.
- **Steam by default:** a game you name starts from Steam unless you name another launcher ("from Epic", "from
  another launcher"); `gaming.default_launcher`. "Move yourself, you're covering it" moves the mini HUD off that spot
  (never an app window); "undo" puts back everything one request did.
- **Tell the bubble where to sit:** "move yourself to the right top side", "sit in the top left corner", "a bit to
  the left", "stay put", "go back", "find your own spot". Told to move again he goes further each time, then off that
  edge; "still covering", "further" and "move" right after mean him. He keeps off a window's close button and says
  so. Conversation replies that claim an action go to the tools instead; "then do it" does what he promised.
- **The tab that's open:** "open YouTube tab" goes to the YouTube tab you have; only "a new YouTube tab" opens
  another. A scroll after "focus Steam" scrolls Steam, not the window you were in.
- **Things by where they are:** "show me the small box near Grades posting", "the box between A and B", "do you see
  the box…?" point at it, found by the words next to it. By voice too, however it comes out ("in Brave, do you see
  the little box near Grades posting", "a small box, do you see it?", "collectible box near Principles of Biology",
  "on the right side"); "the small box" shows the first and names the others, "that's not the box" shows the next,
  "show it to me" means the box just asked about, and he says whether it's ticked.
- **Reads the boxes:** "read me the ones not checked", "which items are unchecked": the boxes on screen by their
  labels. "Read me the bullet points" looks at the screen; the conversation no longer says what's on the screen.
- **Quicker answers:** the volume, timers ("set a timer for 2 minutes", "cancel the timer"), RAM in a sentence you
  can follow, "close it" after a window command, "close this tab" right after he opened one.
- **Silent mic:** two turns in a row with nothing coming in, and he says which mic is silent and which one to pick.
- **Fixes:** scrolling Brave or Steam, centering a window, checkboxes near a thing, undo across monitors, buttons in
  an app's dialog ("Close all" in Brave), misheard Notepad and GG, notes for the model no longer read out, "close X, I mean Y", "paste to PowerShell",
  "put them side by side", pointing from the small bubble, clicks staying in the window in front, Call of Duty
  and Logitech G HUB by name, long talk to someone else left alone, and more
  (see `docs/NEXT_STEPS.md`).

## 3.1.0 (2026-11-30)

First public beta. Not yet published; the release is a draft until the owner reviews it.

- **Setup for beginners:** `Setup JARVIS.cmd` checks the PC, shows the hardware tier, and asks before each install or
  large download (.NET 10 SDK, Ollama and `qwen3:8b`, speech and voice models, the optional vision model and the Brave
  extension). It writes `logs\setup-<date>.log`.
- **First-run welcome:** name, microphone (the Windows default unless you pick one), voice with a preview, and push-to-talk key.
- **Portable package:** `scripts\package.ps1` makes `JARVIS-<version>-win-x64.zip` (JARVIS.exe, no .NET needed) with
  `Start JARVIS.cmd`, a source ZIP, and `SHA256SUMS.txt`. Settings, tokens, logs, data and models are never packaged.
- **Updates without Git:** `scripts\update-from-zip.ps1` backs up your settings and keeps your models, data and logs.
  `scripts\update.ps1` now says clearly when there is no Git history.
- **Microphone:** the Windows default microphone is used unless one is chosen (`audio.microphone_name` is empty).
- **Speech threads:** automatic (`speech.threads` 0 = your processor count minus two, from 2 to 8).
- **Greeting:** the HUD greets the owner by `owner_name`, not a placeholder name.
- **Privacy:** personal names and private examples were removed from code, tests and docs. See `docs/SECURITY_REVIEW.md`.
- **Last microphone clip is off by default:** `audio.save_last_clip` is `false`.
- **Brave extension 1.11.0:** asks for permission one site at a time, only when you click. No "allow all sites" button.
- **Older folder moves:** `%LOCALAPPDATA%\SalemJarvis` moves to `%LOCALAPPDATA%\JARVIS` on first start (app and setup
  scripts). Nothing is overwritten.
- **Update check without Git:** portable and ZIP copies check the latest GitHub release (when `updates.check` is on).
- **Uninstall:** `scripts\uninstall.ps1` asks before each item. Personal data is removed by default; settings and
  downloaded files are kept by default. `-WhatIf` shows the plan.
- **Portable setup:** `Setup JARVIS.cmd` works in the portable folder too; it skips the SDK and the build there.
- **Pinned downloads:** the VAD, keyword-spotting and full Kokoro files are pinned by SHA-256, and their hashes were
  recomputed from the downloads. The Whisper model is not yet pinned (see `docs/SECURITY_REVIEW.md`).
- **GitHub Actions:** every action is pinned to a full commit SHA.
- **Tests:** 269 C# tests, 22 HUD welcome checks (jsdom), and 135 PowerShell setup, update, package and uninstall checks
  (including static Windows PowerShell 5.1 checks).
- **Not yet tested on Windows:** clean install and removal, the live first-run welcome, real downloads, the anti-cheat
  "hands off" mode with a live game, Windows PowerShell 5.1, the Brave extension on a live Brave, and the microphone on
  other hardware.

- "Play the video X" plays a video or song on the PC; "pause" and "play" reach whatever is playing (Windows Media
  Player, VLC, Spotify), not only YouTube in Brave. Names are never turned into websites he didn't ask for.
- Games with a kernel anti-cheat (Call of Duty and others): JARVIS lets go of everything until the game closes, so the
  game can go online. Program names are read without opening any program.
- "Show me the first profile", "click the last account", "open Dr. Lee profile": profiles and other tiles by
  place (left to right, the + tile not counted) or by name, in the app in front. Names said while an app is open
  are never opened as websites.
- A request that's stopped always ends: JARVIS is never left "thinking".

## 3.0.0

First public version of JARVIS V3 (Native Edition).

- Push-to-talk on any key or mouse button (default: Mouse 5), with an optional "Jarvis" wake word.
- Speech-to-text with whisper.cpp, and spoken replies with Kokoro (or Piper) voices.
- Replies from a local model through Ollama. Ollama must be on a loopback address.
- Windows control: windows and monitors, desktop icons (tidy, arrange, undo), apps, games (Steam library),
  Brave tabs, files (moves, renames and recycles wait for a yes; nothing is deleted permanently), screenshots.
- Lessons from correction: JARVIS saves what you taught him after he does the right thing.
- A HUD with settings and modes, and gaming detection that keeps JARVIS quiet while a game runs.
- Release notices from GitHub every ten minutes (`updates.check`; on by default, set it to false to turn it off).
- Optional read-only Gmail and Calendar after you say "connect Google".
