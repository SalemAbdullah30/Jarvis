# JARVIS V3 (Native Edition)

A local voice assistant for Windows, written in C# on .NET 10. It runs in the notification area. You press a
key to talk, and it can open apps and games, move and tidy windows and desktop icons, control Brave tabs,
read your mail and calendar if you connect Google, and more. Speech recognition and the chat model run on
your PC. Nothing leaves your PC unless you turn on a feature that needs the network (see [Privacy](#privacy)).

> **Placeholder name.** The code and `config\persona.md` say "Salem" where JARVIS should say your name.
> JARVIS replaces it with `owner_name` from your settings. Set it once (see [Settings](#settings)).

## Requirements

- Windows 10 or 11, 64-bit.
- [Ollama](https://ollama.com) running on this PC with the chat model JARVIS is set up for: `ollama pull qwen3:8b`.
  Ollama is installed and run by you. JARVIS only talks to the Ollama server; it never downloads a model.
- The .NET 10 SDK, to build from source.

## Install (from source)

Run these from the folder you cloned into, in PowerShell:

1. `powershell -ExecutionPolicy Bypass -File scripts\setup-speech.ps1`
   Downloads the Whisper speech model (about 466 MB) and whisper.cpp. Each download's SHA-256 is checked.
2. `powershell -ExecutionPolicy Bypass -File scripts\setup-kokoro-wake.ps1`
   Downloads the Kokoro voice and the "Jarvis" wake word. Checksums are checked where published.
3. `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`
   Builds in Release and runs the test suite.
4. `powershell -ExecutionPolicy Bypass -File scripts\run.ps1`
   Starts JARVIS in the notification area.

Push-to-talk is the mouse forward side button ("Mouse 5") by default. Change it with `push_to_talk.key`.

Optional: `scripts\setup-browser.ps1` sets up the JARVIS Tab Control extension for Brave.

## Settings

Everything is in `config\jarvis.json`, with comments. Changes made in the HUD's settings are saved to
`config\user-settings.json`, which is layered over `jarvis.json`; delete that file to go back. Restart
JARVIS after a change. A bad value is logged and the default is used.

| Setting | What it does |
| --- | --- |
| `owner_name` | The name JARVIS uses for you. Letters, spaces, apostrophes and hyphens, up to 40. Defaults to "Sir". |
| `push_to_talk.key` | The key or mouse button that starts listening. |
| `wake_word` | The "Jarvis" wake word and its sensitivity. |
| `updates.check` | `true` by default, so people hear about new releases. Set `false` to turn the check off. |
| `updates.repo` | The GitHub repository to check, as `owner/name`. |
| `model.ollama_url` | Must be a loopback address (`127.0.0.1`). Anything else is refused at startup. |

## Privacy

- **Speech and the chat model run locally.** Recognition uses whisper.cpp and the model is served by your
  Ollama. Audio of your last turn is kept in `data\recordings\last.wav` and overwritten each time.
- **Your data stays on the PC.** Logs go to `logs\`, and history, lessons and reminders go to `data\`. Both
  are git-ignored, so they are never committed or published with the code.
- **Network access is limited.** The outbound connections are: the release check (on by default; `updates.check` `false` turns it off), and Gmail and Calendar, read-only, only after you say "connect Google". The Brave extension talks to
  JARVIS on `127.0.0.1` only.
- **Secrets stay out of the repository.** The Google client file (`config\google-client.json`) and your
  sign-in token (`data\google-token.bin`, encrypted with Windows DPAPI for your account) are git-ignored.

See [SECURITY.md](SECURITY.md) for what JARVIS does and does not do to your PC.

## Updates

JARVIS checks the latest published GitHub release about every ten minutes, from the first minute after it starts. When a newer one is published, it shows a tray notification and a card on the HUD right away, and says so out loud once it is allowed to speak (not during a game, muted, or quiet mode; it waits until then).
Ask "what's new" to hear the release notes. JARVIS never downloads or installs a release by itself. To update,
close JARVIS, get the new version, and run `scripts\build.ps1` again.

If you cloned the repository (it has a `.git` folder), "update yourself" pulls the latest code with a
fast-forward only, builds, and restarts JARVIS (`scripts\update.ps1`).

## Layout

```
src/Jarvis.Core     logic with no Windows calls: config, speech rules, tools, desktop planning, updates
src/Jarvis.App      the Windows app (JARVIS.exe): tray, microphone, HUD, Windows APIs
tests/Jarvis.Tests  the test suite, run with: dotnet run --project tests\Jarvis.Tests -nologo
config\             jarvis.json, persona.md (the personality), presets, wake words, protected processes
hud\                the HUD (HTML, CSS, JavaScript; no external files)
browser-extension\  JARVIS Tab Control for Brave (optional)
scripts\            setup, build, run and update scripts (PowerShell)
docs\               GOOGLE_SETUP.md and PLAN.md (design notes)
```

## Development

- `AGENTS.md` holds the rules for contributors and AI coding agents: local first, no synthetic keyboard or
  mouse input, no focus stealing, protected paths, and no model changes without approval.
- The tests cover the logic in `Jarvis.Core`. Anything that touches Windows (speech on a real microphone,
  windows, games, the HUD) needs a manual check on Windows; the tests don't cover it.

## License

MIT. See [LICENSE](LICENSE).
