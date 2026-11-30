# Changelog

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
- **Tests:** 264 C# tests, the HUD welcome test (jsdom), and the setup, update and package tests.
- **Not yet tested on Windows:** clean install and removal, the live first-run welcome, real downloads, the anti-cheat
  "hands off" mode with a live game, Windows PowerShell 5.1, and the microphone on the owner's hardware.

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
