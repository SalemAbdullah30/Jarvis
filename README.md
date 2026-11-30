# JARVIS V3: a voice assistant for Windows

**Beta 3.1.0.** JARVIS is a local voice assistant for Windows. It runs in the notification area. You hold a key,
speak, and it answers out loud and can open apps and games, move and tidy windows and desktop icons, control Brave
tabs, play videos on your PC, and read your mail and calendar if you connect Google.

Speech recognition and the chat model run on your PC. Nothing leaves your PC except the update check and, only if you
connect it, read-only Gmail and Calendar. See [Privacy](#privacy).

> **Beta warning.** This is the first public beta. It has been built and tested with automated tests, but the
> Windows-only parts (microphone, windows, games, the HUD, the installer scripts and the anti-cheat "hands off" mode)
> still need testing on more PCs. Read [Known limits](#known-limits) before you rely on it. Please report problems
> with the [bug-report guide](docs/BUG_REPORTS.md).

## Screenshots and demo video

- **Screenshots: not added yet.** Planned: the HUD home screen, the first-run welcome, the settings page, the tray orb.
- **Demo video: not added yet.** Planned: a short clip of a push-to-talk request and the reply.

Nothing is shown here until the real captures exist.

## Features

- **Talk to it.** Hold a key (Mouse 5, the forward side button, by default) and speak. The "Jarvis" wake word is on by
  default and needs the wake-word models from setup. Speech is recognised on your PC by whisper.cpp.
- **Spoken replies** with a local voice: Kokoro by default, Piper as a fallback.
- **Local chat model** through Ollama. The default is `qwen3:8b`.
- **Optional screen help.** With the vision model `qwen3-vl:8b`, JARVIS can look at a window and answer questions about
  it, and point to controls. Not needed for everyday use.
- **Windows control.** Windows and monitors (focus, move, minimize, maximize, close), apps, desktop icons (tidy, arrange,
  undo), and a clipboard history.
- **Files, with your yes.** Moving, renaming or recycling a file waits for your confirmation. Nothing is deleted
  permanently.
- **Browser and media.** Brave tab control and YouTube, plus playing a video or song from your PC. Pause and play work
  in Windows Media Player, VLC and Spotify too.
- **Games.** A Steam library and profiles by place or name, and a "hands off" mode for games with anti-cheat (see below).
- **Notes, reminders and a briefing** ("what's new", "the briefing").
- **Optional Google.** Read-only Gmail and Calendar after you say "connect Google".
- **HUD and settings.** A small window with modes and settings, and a first-run welcome that asks your name, microphone,
  voice and push-to-talk key.
- **Release notices.** JARVIS tells you about a newer release. It never installs one by itself.

## Hardware requirements

These are the setup script's tiers. Sizes are approximate.

| Tier | Memory (RAM) | Graphics memory | What to expect |
| --- | --- | --- | --- |
| Limited | under 12 GB | any | It runs, but replies can be slow. Close other large apps. |
| Good | 12 to 15 GB | under 8 GB | The default model works well while other big apps are closed. |
| Recommended | 16 GB or more, or 12 GB with 8 GB graphics memory | 8 GB or more | Enough memory for the default model and for games. |

- Windows 10 or 11, 64-bit. Windows only.
- A microphone. JARVIS uses the Windows default microphone unless you pick another in the welcome or settings.
- Disk space: about 10 GB free for the speech, voice and chat-model files. The vision model needs about 9 GB more.
- Graphics: no graphics card is needed. Without graphics memory the model runs on the processor, which is slower.

## Install

### Option 1: beginner setup from source (recommended for now)

1. Install [Git](https://git-scm.com) if you don't have it, then clone or download this repository and unzip it.
2. Double-click **Setup JARVIS.cmd** in the folder.
3. The setup checks your PC and tells you what it found. It then asks before installing anything:
   - the .NET 10 SDK (through `winget`),
   - Ollama (through `winget`), and the chat model `qwen3:8b`,
   - the speech and voice models (about 2 GB),
   - optionally the Brave extension, and the vision model.

   Answer yes or no at each question. Nothing large is downloaded without a yes.
4. It builds JARVIS, runs the tests and starts it. Log files are in `logs\`, with names like `setup-<date>.log`.

### Option 2: portable download (no build)

1. Download `JARVIS-<version>-win-x64.zip` from the release page and extract it to a folder you own.
2. Install [Ollama](https://ollama.com) and run `ollama pull qwen3:8b` once.
3. Run the speech and voice setup once from that folder: `powershell -ExecutionPolicy Bypass -File scripts\setup-speech.ps1`
   and `scripts\setup-kokoro-wake.ps1`. They download the models after asking.
4. Double-click **Start JARVIS.cmd**.

The portable folder contains JARVIS.exe and does not need the .NET SDK. Check the download against `SHA256SUMS.txt`
(see [Verify a download](#verify-a-download)).

### Optional: the vision model

JARVIS does not download this by itself. Only pull it if you want screen help:

```
ollama pull qwen3-vl:8b
```

It is several gigabytes. Check the size on ollama.com before you pull it. The setup asks first.

### Optional: the Brave extension

`scripts\setup-browser.ps1` sets up **JARVIS Tab Control** for Brave. It talks only to JARVIS on `127.0.0.1`.
Its permissions are described in [docs/SECURITY_REVIEW.md](docs/SECURITY_REVIEW.md).

## First run

When JARVIS starts for the first time, a welcome asks for four things, one step at a time:

1. **Your name.** JARVIS uses it instead of a default. You can skip and set it later.
2. **Microphone.** The Windows default, or a microphone from the list.
3. **Voice.** Kokoro or Piper, and a preview.
4. **Push-to-talk key.** Mouse 5 by default. Press the key you want, or skip.

The welcome stays on screen until you finish or skip it. Everything it sets can be changed later in the HUD's settings.

## Settings

Everything is in `config\jarvis.json`, with comments. Changes made in the HUD are saved to `config\user-settings.json`,
which is layered over `jarvis.json`. Delete that file to go back to the defaults. Restart JARVIS after a change.
A bad value is reported in the log and the default is used.

| Setting | What it does |
| --- | --- |
| `owner_name` | The name JARVIS uses for you. Letters, spaces, apostrophes and hyphens, up to 40. Default: "Sir". |
| `push_to_talk.key` | The key or mouse button that starts listening. Default: `XButton2` (Mouse 5). |
| `wake_word` | The "Jarvis" wake word, its sensitivity, and "your voice only" with a voice check. |
| `audio.microphone_name` | Part of a microphone's name. Empty uses the Windows default microphone. |
| `speech.threads` | Speech threads. `0` (default) is automatic: your processor count minus two, from 2 to 8. |
| `gaming.hands_off` | `true` by default: lets go of input and the microphone while an anti-cheat game runs. |
| `updates.check` | `true` by default, so you hear about new releases. Set `false` to turn the check off. |
| `updates.repo` | The GitHub repository to check, as `owner/name`. |
| `model.ollama_url` | Must be a loopback address (`127.0.0.1`). Anything else is reported and refused. |

## Updates

**Portable or source ZIP:** download the newer ZIP, close JARVIS, then run:

```
powershell -ExecutionPolicy Bypass -File scripts\update-from-zip.ps1 -ZipPath "C:\Path\To\JARVIS-<new-version>.zip"
```

It backs up your settings to `data\backups\`, then copies the new files. It keeps `config\user-settings.json`,
`config\google-client.json`, `config\mcp.json`, `models`, `tools`, `data` and `logs`. Add `-DryRun` to see the list first.

**Cloned from Git:** say "update yourself" in JARVIS, or run `scripts\update.ps1`. It pulls only if the change is a
fast-forward, then builds and restarts.

JARVIS checks for a newer release about every ten minutes and tells you. It never downloads or installs one by itself.

## Privacy

- **Speech and the chat model run on your PC.** Recognition is whisper.cpp, and the chat model is served by your Ollama.
- **The last turn's audio** is kept in `data\recordings\last.wav` and overwritten each time. This is on by default for
  microphone checks; see the security review's decisions.
- **Your data stays on the PC.** Logs are in `logs\`; history, lessons and reminders are in `data\`. Both are ignored
  by Git and never published with the code.
- **Network access is limited.** The release check (on by default, `updates.check`), and Gmail and Calendar, read-only,
  only after you say "connect Google". The Brave extension talks to JARVIS on `127.0.0.1` only.
- **Secrets stay out of the repository.** The Google client file and your sign-in token are ignored by Git. The token
  is encrypted for your Windows account.

Read [SECURITY.md](SECURITY.md) and [docs/SECURITY_REVIEW.md](docs/SECURITY_REVIEW.md) for what was reviewed and what
still needs testing.

## Known limits

- **Not yet tested on Windows in this release:** a clean install and removal, the first-run welcome on a live PC,
  real speech, voice and model downloads, the portable exe on a machine without the SDK, and the microphone on
  different hardware.
- **Anti-cheat games:** "hands off" mode is designed not to touch anti-cheat software or game processes. A live test
  with an anti-cheat game is still pending. Do not assume a game is compatible until it has been tested.
- **Windows PowerShell 5.1:** the setup scripts are written to run on it, but this has not been tested on 5.1.
- **Brave extension:** the all-sites host permission is still under review (see the security review).

## Troubleshooting

| What you see | What to do |
| --- | --- |
| JARVIS doesn't hear you | Check the Windows default microphone (Settings > System > Sound). Pick a microphone in the welcome or `audio.microphone_name`. Run the HUD's voice check. |
| JARVIS hears you but doesn't answer | Check that Ollama is running (the tray icon, or `ollama list`). Pull the chat model: `ollama pull qwen3:8b`. |
| "The model isn't installed" | Run `ollama pull qwen3:8b`, then restart JARVIS. |
| Setup stopped | Read the newest `logs\setup-<date>.log`. Run `Setup JARVIS.cmd` again; finished steps are skipped. |
| Setup says the .NET 10 SDK is missing | Run `winget install Microsoft.DotNet.SDK.10`, then open a new PowerShell window. |
| A download failed or its checksum didn't match | Run the setup again. A checksum mismatch is never installed on purpose. Report it if it happens twice. |
| Windows warns about an unknown publisher | This beta's executable is not code-signed by a certificate authority. Check the SHA-256 (see below) before you run it. |
| Something else is wrong | Ask JARVIS to "run a check" (it writes `logs\doctor.txt`), then follow [docs/BUG_REPORTS.md](docs/BUG_REPORTS.md). |

## Verify a download

In PowerShell, in the folder with the download:

```
Get-FileHash .\JARVIS-<version>-win-x64.zip -Algorithm SHA256
```

Compare the result with the line for that file in `SHA256SUMS.txt`. They must match exactly.

## FAQ

**Does it work without the internet?** Yes, for everything except the release check and the optional Google connection.

**Does it send my voice to a cloud service?** No. Recognition and voice run on your PC.

**Does it work on macOS or Linux?** No. It is for Windows 10 and 11.

**Can I use it without Brave?** Yes. Brave features are optional; apps, windows, files and media work without them.

**Will it play my games for me?** No. It does the things you ask for on the PC. For games with anti-cheat, "hands off" mode lets go of its input while the game runs.

**Why is the name "Sir" by default?** Until you set `owner_name`, that's what it uses. The welcome asks for your name.

**Where do I report a bug?** Use the [bug-report guide](docs/BUG_REPORTS.md). Remove anything personal from a log before
you send it.

## Development

- `scripts\build.ps1` builds in Release and runs the C# tests.
- `tests\hud` runs the HUD welcome test in jsdom: `npm install`, then `node welcome-test.js ../../hud`.
- `tests\setup\run-setup-tests.ps1` runs the setup, update and packaging tests.
- `scripts\package.ps1` builds the portable folder, the ZIP, the source ZIP and `SHA256SUMS.txt`.
- `AGENTS.md` holds the rules for contributors: local first, no synthetic keyboard or mouse input, no focus stealing,
  protected paths, and no new models without approval.

## Layout

```
src/Jarvis.Core     logic with no Windows calls: config, speech rules, tools, desktop planning, updates
src/Jarvis.App      the Windows app (JARVIS.exe): tray, microphone, HUD, Windows APIs
tests/              the C#, HUD and setup tests
config\             jarvis.json, persona.md (the personality), wake words, protected processes
hud\                the HUD (HTML, CSS, JavaScript; no external files)
browser-extension\  JARVIS Tab Control for Brave (optional)
scripts\            setup, build, run, update and package scripts (PowerShell)
docs\               release notes, the security review, the bug-report guide, and design notes
```

## License

MIT. See [LICENSE](LICENSE).
