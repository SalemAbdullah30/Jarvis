# JARVIS V3 (Native Edition)

Salem's local voice assistant for Windows, rebuilt in C# (.NET 10). It runs as a small orb in the
notification area and stays out of the way of games.

## What works now (milestone 1)

- **Push-to-talk** on any key or mouse button (default: mouse forward side button, "Mouse 5").
  - `toggle`: tap to start, tap again or just stop talking to finish.
  - `hold`: talk while the key is held.
  - Works while a game has focus. JARVIS only listens to the key; the key still reaches the game.
- Start and stop chimes, and the orb changes colour: cyan = ready, orange = listening,
  purple = gaming, grey = paused.
- The microphone opens only while you talk. The last turn is saved as `data\recordings\last.wav`.
- **Modes**: Standby, Normal, Maximum AI (tray menu). A running game switches to **Gaming** by
  itself and unloads the model from video memory, then switches back when the game closes.

Not yet: understanding what you said (speech-to-text) and answering. That is milestone 2. See
`docs/NEXT_STEPS.md`.

## First run

1. Install the .NET 10 SDK once, if `dotnet --list-sdks` shows no 10.x:
   `winget install Microsoft.DotNet.SDK.10`
2. Build and test:
   `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`
3. Start it:
   `powershell -ExecutionPolicy Bypass -File scripts\run.ps1`
4. Tap your forward side button, say something, then stop talking. Check `logs\jarvis-<date>.log`.

## Settings

Everything is in `config\jarvis.json` (tray orb > Open settings). Restart JARVIS after a change.
Wrong values are explained in the log, and the default is used instead.

## Layout

```
src/Jarvis.Core    logic with no Windows calls: config, push-to-talk, modes, games, Ollama, audio
src/Jarvis.App     the Windows exe (JARVIS.exe): tray, Raw Input, microphone, sounds
tests/Jarvis.Tests dependency-free tests: dotnet run --project tests\Jarvis.Tests
config/            jarvis.json
docs/              PLAN.md, NEXT_STEPS.md
```
