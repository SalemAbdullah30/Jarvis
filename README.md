# JARVIS V3 (Native Edition)

Salem's local voice assistant for Windows, rebuilt in C# (.NET 10). It runs as a small orb in the
notification area and stays out of the way of games.

## What works now (milestones 1 and 2)

- **Push-to-talk** on any key or mouse button (default: mouse forward side button, "Mouse 5").
  - `toggle`: tap to start, tap again or just stop talking to finish.
  - `hold`: talk while the key is held.
  - Works while a game has focus. JARVIS only listens to the key; the key still reaches the game.
- Start and stop chimes, and the orb changes colour: cyan = ready, orange = listening,
  purple = gaming, grey = paused.
- The microphone opens only while you talk. The last turn is saved as `data\recordings\last.wav`.
- **Modes**: Standby, Normal, Maximum AI (tray menu). A running game switches to **Gaming** by
  itself and unloads the model from video memory, then switches back when the game closes.

- **Understands you and answers**: speech-to-text with whisper.cpp (small.en, on the CPU so games
  keep the GPU), then a reply from qwen3:8b through Ollama. The reply shows as a quiet notification
  (no sound; Windows holds it back in fullscreen games) and in the log. The orb turns gold while
  thinking. It remembers the last few turns for follow-ups and forgets after 5 quiet minutes.
- Personality and speaking style: `config\persona.md`.

- **Speaks the answer** with Piper (your old JARVIS voices; JARVIS High first, then Alan).
  Tap Mouse 5 while he talks to cut him off.

- **Controls the PC**: open, focus, move between monitors, minimize, maximize, restore and close
  windows; open apps, websites, folders and files; Everything file search; RAM/CPU/GPU; close a
  program (protected list); volume and media; timers and reminders; admin PowerShell. Every action
  is logged in `logs\actions-<date>.jsonl`.

- **Games**: "launch Call of Duty from Steam" starts the game itself (Steam and Epic libraries are
  read from the launchers' own files).
- **The HUD**: one screen, the orb in the middle, no tabs and no chat log. Left: CPU, GPU, temperature,
  RAM, video memory, top apps, mode, push-to-talk on/off, timers. Right: both monitors with every
  window (focus, move to the other monitor, minimize, maximize, restore, close), Brave tabs (switch,
  close, new tab), media and volume. Bottom: launch any app or game, with pinned favourites. Centre:
  click the orb to talk, or type to JARVIS; the last thing you said and his answer. The gear opens every
  setting over the same screen, including "press the key you want" for push-to-talk; saving restarts
  JARVIS. Open it by clicking the tray orb, from the tray menu, or by saying "open the HUD".
  It's a frameless Edge app window served by JARVIS on 127.0.0.1 with a per-session key, and it
  closes by itself when a game starts.

Not yet: Explorer tabs, project tools, file moves, screen reading. See `docs/NEXT_STEPS.md`. See `docs/NEXT_STEPS.md`.

## First run

1. Install the .NET 10 SDK once, if `dotnet --list-sdks` shows no 10.x:
   `winget install Microsoft.DotNet.SDK.10`
2. Download the speech model once (about 466 MB, checksum-verified):
   `powershell -ExecutionPolicy Bypass -File scripts\setup-speech.ps1`
   and the voice once: `powershell -ExecutionPolicy Bypass -File scripts\setup-voice.ps1`
3. Build and test:
   `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`
4. Start it:
   `powershell -ExecutionPolicy Bypass -File scripts\run.ps1`
5. Tap your forward side button, ask something, then stop talking. The answer pops up by the clock.

## Settings

Everything is in `config\jarvis.json` (tray orb > Open settings). Restart JARVIS after a change.
Wrong values are explained in the log, and the default is used instead.

## Layout

```
src/Jarvis.Core    logic with no Windows calls: config, push-to-talk, modes, games, Ollama, audio
src/Jarvis.App     the Windows exe (JARVIS.exe): tray, Raw Input, microphone, sounds
tests/Jarvis.Tests dependency-free tests: dotnet run --project tests\Jarvis.Tests
config/            jarvis.json
hud/               the HUD (HTML, CSS, JS; no external files)
browser-extension/ the JARVIS Tab Control extension for Brave
docs/              PLAN.md, NEXT_STEPS.md
```
