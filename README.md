# JARVIS: a voice assistant for Windows

JARVIS lives on your PC. You talk to him, he talks back, and he can open apps and games, move windows, control Brave
tabs, play music and videos, and more. Everything runs on your own PC.

## Install (3 steps)

**You need:** Windows 10 or 11 (64-bit), a microphone, about 10 GB of free space, and 16 GB of memory for the best
speed (8 GB works, just slower).

1. **Download** [**JARVIS.zip**](https://github.com/SalemAbdullah30/Jarvis/releases/latest/download/JARVIS.zip).
   This link always gives the newest version. (Don't use the green "Code" button: that's the source code.)
2. **Unzip it:** right-click **JARVIS.zip** > **Extract All** > **Extract**. You get a folder called **JARVIS**.
   Put it somewhere it can stay, like **Documents**.
3. **Set it up:** open the **JARVIS** folder and double-click **Setup JARVIS.cmd**. A black window opens and asks
   one question, *"Install everything JARVIS needs now?"* Press **Enter**. Then wait: it downloads about 6 GB (the
   AI model, his voice and his hearing), which can take 10 to 30 minutes. If Windows asks "Do you want to allow
   this app to make changes?", click **Yes**. When it's done, JARVIS opens by himself.

That's it. **Next time, double-click Start JARVIS.cmd** in the same folder. If anything is ever missing, it tells you
and offers to fix it.

## Using JARVIS

- **The first time,** his window (the HUD) opens with a short welcome: your name, your microphone, his voice and
  your talk button. Pick your headset's microphone there if it isn't the Windows default.
- **To talk to him:** say **"Jarvis"**, wait for "Yes, sir?", then talk. Or hold the **talk button** (Mouse 5, the
  forward side button on most mice) while you talk, and let go when you're done.
- **Where he is:** a small dot on the **top edge of your screen** (rest the mouse on it; click it to talk,
  double-click to open his window). He also sits in the **tray** by the clock (click the **^** arrow if you don't
  see him). Closing his window doesn't close him; he keeps running there.
- **Quit:** right-click him in the tray > **Quit JARVIS**.

## If something doesn't work

Ask JARVIS **"run a check"**, or right-click him in the tray > **Run health check**. He says what's wrong and how to fix it.
Most problems are fixed by **double-clicking Setup JARVIS.cmd again**: it only adds what's missing.

| What you see | What to do |
| --- | --- |
| Windows says it **protected your PC** or **blocked** JARVIS ("Application Control" / Smart App Control) | Click **More info** > **Run anyway** if it's offered. If not: Windows Security > App & browser control > **Smart App Control** > **Off**. JARVIS isn't signed by a paid certificate yet, so new Windows 11 PCs block it. |
| **"Jarvis" does nothing**, but the talk button works | At startup he says why. Usually it's the Visual C++ runtime: run **Setup JARVIS.cmd** again (it installs it), then restart JARVIS. |
| He **doesn't hear you** at all | Open his window > Settings > **Microphone**, pick your headset, and watch the meter move when you talk. Also check Windows Settings > Privacy & security > **Microphone** > "Let desktop apps access your microphone" is **On**. |
| He hears you but **doesn't answer** | Ollama (the program that runs his brain) isn't running or the model is missing. Run **Setup JARVIS.cmd** again. |
| **No voice** | Run **Setup JARVIS.cmd** again: it downloads the voice files that are missing. |
| You **can't see the small dot** | It's at the top edge of the screen and moves off things you're reading. If you right-clicked it, it's hidden: tray > **Mini HUD** brings it back. |
| Still stuck | Send the person who gave you JARVIS the newest file in the **logs** folder (`jarvis-<date>.log`) and `logs\doctor.txt`. |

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

## More install options

### From the source code (for developers)

1. Install [Git](https://git-scm.com), clone or download this repository, and unzip it.
2. Double-click **Setup JARVIS.cmd**. It also installs the .NET 10 SDK (through `winget`), builds JARVIS, runs the tests
   and starts it.
3. Next time, double-click **Start JARVIS.cmd**.

If the speech and voice files aren't all there (setup was skipped or stopped halfway), **Start JARVIS.cmd** lists
what's missing and asks before downloading it. Running **Setup JARVIS.cmd** again does the same: it adds only what's
missing.

### Optional: the vision model

JARVIS does not download this by itself. Only pull it if you want screen help:

```
ollama pull qwen3-vl:8b
```

It is several gigabytes. Check the size on ollama.com before you pull it. The setup asks first.

### Optional: the Brave extension

`scripts\setup-browser.ps1` sets up **JARVIS Tab Control** for Brave. It talks only to JARVIS on `127.0.0.1`.
Its permissions are described in [docs/SECURITY_REVIEW.md](docs/SECURITY_REVIEW.md).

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
powershell -ExecutionPolicy Bypass -File scripts\update-from-zip.ps1 -ZipPath "C:\Path\To\JARVIS.zip"
```

It backs up your settings to `data\backups\`, then copies the new files. It keeps `config\user-settings.json`,
`config\google-client.json`, `config\mcp.json`, `models`, `tools`, `data` and `logs`. Add `-DryRun` to see the list first.

**Cloned from Git:** say "update yourself" in JARVIS, or run `scripts\update.ps1`. It pulls only if the change is a
fast-forward, then builds and restarts.

JARVIS checks for a newer release about every ten minutes and tells you. It never downloads or installs one by itself.

If you ran an earlier version, its `%LOCALAPPDATA%\SalemJarvis` folder moves to `%LOCALAPPDATA%\JARVIS` the first time
it starts. Files that JARVIS already has are never overwritten, and the old folder is kept if a file can't be moved.

## Uninstall

```
powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1
```

The script asks before each item. Personal data is removed by default: your conversation history and memory, voice
print, recordings and screenshots, the Google sign-in, the Brave token and the logs. Your settings and the downloaded
speech and voice files are kept by default, so a reinstall is quick. It also removes JARVIS's Windows startup entry.
It does not delete the program folder or Ollama. It tells you how to remove those and how to revoke Google access.
Add `-WhatIf` to see what it would remove, without changing anything.

## Privacy

- **Speech and the chat model run on your PC.** Recognition is whisper.cpp, and the chat model is served by your Ollama.
- **The last turn's audio** is kept in `data\recordings\last.wav` only if you turn on `audio.save_last_clip`. It is off by
  default. When it is on, the file is overwritten each time.
- **Your data stays on the PC.** Logs are in `logs\`; history, lessons and reminders are in `data\`. Both are ignored
  by Git and never published with the code.
- **Network access is limited.** The release check (on by default, `updates.check`), and Gmail and Calendar, read-only,
  only after you say "connect Google". The Brave extension talks to JARVIS on `127.0.0.1` only.
- **Secrets stay out of the repository.** The Google client file and your sign-in token are ignored by Git. The token
  is encrypted for your Windows account.

Read [SECURITY.md](SECURITY.md) and [docs/SECURITY_REVIEW.md](docs/SECURITY_REVIEW.md) for what was reviewed and what
still needs testing.

## Known limits

- **Not yet tested on Windows in this release:** a clean install and removal, the portable setup on a clean PC, the
  uninstall script, the first-run welcome on a live PC, real speech, voice and model downloads, and the microphone on
  different hardware.
- **Anti-cheat games:** "hands off" mode is designed not to touch anti-cheat software or game processes. A live test
  with an anti-cheat game is still pending. Do not assume a game is compatible until it has been tested.
- **Windows PowerShell 5.1:** the setup scripts are checked for 5.1 syntax by the tests, but they have not been run on 5.1 yet.
- **Brave extension:** it asks for permission one site at a time, only when you click. You can remove a site's permission at any time.

## More troubleshooting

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
Get-FileHash .\JARVIS.zip -Algorithm SHA256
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
