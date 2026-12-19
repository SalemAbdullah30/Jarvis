<p align="center">
  <img src="docs/images/banner.svg" alt="JARVIS: a voice assistant for your Windows PC" width="100%">
</p>

<p align="center">
  <a href="https://github.com/SalemAbdullah30/Jarvis/releases/latest"><img alt="Latest version" src="https://img.shields.io/github/v/release/SalemAbdullah30/Jarvis?style=flat-square&label=version&color=7fdbff&labelColor=0e1217"></a>
  <a href="https://github.com/SalemAbdullah30/Jarvis/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/SalemAbdullah30/Jarvis/total?style=flat-square&color=5be3a8&labelColor=0e1217"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-a99bff?style=flat-square&labelColor=0e1217">
  <a href="https://github.com/SalemAbdullah30/Jarvis/actions/workflows/windows.yml"><img alt="Windows build" src="https://img.shields.io/github/actions/workflow/status/SalemAbdullah30/Jarvis/windows.yml?branch=main&style=flat-square&label=build&labelColor=0e1217"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-ffd27a?style=flat-square&labelColor=0e1217"></a>
</p>

<p align="center">
  <a href="https://github.com/SalemAbdullah30/Jarvis/releases/latest/download/JARVIS.zip"><img src="docs/images/download.svg" alt="Download JARVIS.zip" width="340"></a>
  <br>
  <sub>Free. Windows 10 or 11, 64-bit. The download is 40 MB; setup adds about 6 GB.</sub>
</p>

<p align="center">
  <img src="docs/images/hud-home.png" alt="JARVIS's window: greeting, status of the model, hearing and voice, this PC's load, and the last thing you said and his answer" width="100%">
</p>

## Install in 3 steps

<p align="center">
  <img src="docs/images/install.svg" alt="1. Download JARVIS.zip. 2. Right-click it, Extract All. 3. Double-click Setup JARVIS.cmd and press Enter." width="100%">
</p>

1. **Download** [JARVIS.zip](https://github.com/SalemAbdullah30/Jarvis/releases/latest/download/JARVIS.zip).
2. **Right-click it > Extract All.** You get a **JARVIS** folder. Keep it somewhere it can stay, like Documents.
3. **Double-click Setup JARVIS.cmd** and press **Enter**. It downloads the AI model, his voice and his hearing
   (about 6 GB, 10 to 30 minutes). If Windows asks to allow changes, click **Yes**. JARVIS opens when it's done.

**Next time:** double-click **Start JARVIS.cmd**.

> [!TIP]
> Windows says it **protected your PC**? Click **More info > Run anyway**. Still blocked ("Smart App Control")? See
> [If something doesn't work](#if-something-doesnt-work).

## First start

<p align="center">
  <img src="docs/images/hud-welcome.png" alt="The welcome: what should JARVIS call you" width="80%">
</p>

A short welcome asks for **your name**, **your microphone**, **his voice** and **your talk button**. Pick your headset's
microphone if it isn't the Windows default. You can change everything later in his window.

## Talk to him

<p align="center">
  <img src="docs/images/talk.svg" alt="Say Jarvis, or hold Mouse 5 while you talk" width="100%">
</p>

**Try saying:**

| You say | He does |
| --- | --- |
| "Open Steam." | Opens Steam. |
| "Switch to the YouTube tab." | Goes to the YouTube tab that's already open in Brave. |
| "Move Brave to monitor 2." | Moves the window. |
| "Set a timer for 10 minutes." | Counts down and tells you when it's done. |
| "Turn the volume down." | Lowers the volume. |
| "What's using my RAM?" | Names the apps using the most memory. |
| "Do you see the box next to Grades posting?" | Points at it on your screen. |
| "Remember that my favourite game is Rocket League." | Keeps it for next time. |
| "Run a check." | Checks himself and tells you what to fix. |

**Where he is:** a small dot on the **top edge of your screen** (rest the mouse on it; click to talk, double-click to
open his window), and in the **tray** by the clock (click the **^** arrow if you don't see him). Closing his window
doesn't close him. To quit: right-click him in the tray > **Quit JARVIS**.

## What he can do

<table>
  <tr>
    <td width="33%" valign="top"><b>Talks back</b><br>Answers out loud with a natural voice. Understands you with speech recognition on your PC.</td>
    <td width="33%" valign="top"><b>Apps and games</b><br>Opens apps, your Steam games and folders, and keeps quiet while you play.</td>
    <td width="33%" valign="top"><b>Windows and screens</b><br>Moves, minimizes and arranges windows across monitors.</td>
  </tr>
  <tr>
    <td valign="top"><b>Brave tabs and YouTube</b><br>Switches, opens and closes tabs, and plays videos and music.</td>
    <td valign="top"><b>Your PC</b><br>Volume, timers, memory and CPU, Wi-Fi and Bluetooth, the clipboard.</td>
    <td valign="top"><b>Looks at your screen</b><br>Optional: answers questions about what's on screen and points at things.</td>
  </tr>
</table>

<p align="center">
  <img src="docs/images/hud-voice.png" alt="Voice and mic settings: talk button, tap or hold to talk, wake word, sensitivity, microphone" width="80%">
</p>

## Private by design

<p align="center">
  <img src="docs/images/how-it-works.svg" alt="You talk, Whisper hears, qwen3 on Ollama thinks, JARVIS acts and answers with the Kokoro voice, all on your PC" width="100%">
</p>

Your voice, your questions and his answers never leave your PC. There's no account and no cloud AI. The only things
that go online are the check for a new version and, if you turn it on yourself, read-only Gmail and Calendar.

## If something doesn't work

Ask him **"run a check"**, or right-click him in the tray > **Run health check**. He says what's wrong and how to fix it.
Most problems go away by **double-clicking Setup JARVIS.cmd again**: it only adds what's missing.

| Problem | Fix |
| --- | --- |
| Windows **blocks** JARVIS ("Application Control", Smart App Control) | Windows Security > App & browser control > **Smart App Control** > **Off**. JARVIS isn't signed by a paid certificate yet, so some new Windows 11 PCs block it. |
| **"Jarvis" does nothing**, but the talk button works | He says why when he starts. Usually the Visual C++ runtime is missing: run **Setup JARVIS.cmd** again, then restart him. |
| He **doesn't hear you** | His window > **Voice & mic** > pick your headset, and watch the meter move when you talk. Also: Windows Settings > Privacy & security > **Microphone** > "Let desktop apps access your microphone" **On**. |
| He hears you but **doesn't answer** | Ollama (his brain) isn't running, or the model is missing. Run **Setup JARVIS.cmd** again. |
| **No voice** | Run **Setup JARVIS.cmd** again: it downloads the missing voice files. |
| You **can't see the dot** on the top edge | If you right-clicked it, it's hidden: tray > **Mini HUD** brings it back. |
| Still stuck | Send the newest file in the **logs** folder (`jarvis-<date>.log`) and `logs\doctor.txt` to the person who gave you JARVIS, or [open an issue](https://github.com/SalemAbdullah30/Jarvis/issues). |

## What your PC needs

| | Works | Best |
| --- | --- | --- |
| **Windows** | 10 or 11, 64-bit | 11 |
| **Memory** | 8 GB (slower answers) | 16 GB or more |
| **Graphics** | none needed | 8 GB of graphics memory |
| **Free space** | 10 GB | 20 GB with the optional screen help |
| **Microphone** | any | a headset |

## On your iPhone (test builds)

| App | What it does | Get it |
| --- | --- | --- |
| **JARVIS** (green) | Controls the iPhone itself: press the Action Button and talk to open apps, write WhatsApp messages, set alarms and timers, use your calendar and reminders. iPhone 15 Pro or newer, iOS 26. | [JARVIS-Mobile.ipa](https://github.com/SalemAbdullah30/Jarvis/releases/download/mobile/JARVIS-Mobile.ipa) · [guide](ios-mobile/README.md) |
| **JARVIS PC** (blue) | A remote for JARVIS on your PC, on your home Wi-Fi. | [JARVIS-iPhone.ipa](https://github.com/SalemAbdullah30/Jarvis/releases/download/iphone/JARVIS-iPhone.ipa) · [guide](ios/README.md) |

Both are unsigned: sign them on the phone with ESign, Sideloadly or AltStore.

## On a home server (Linux)

JARVIS can live on an always-on Ubuntu box too: a mic and speaker in the room, **no wake word** ("Can you open Steam
on my second monitor?" just works, talk between people is ignored), "Jarvis, turn on my PC" by Wake-on-LAN, and the
model and speech-to-text running there instead of on your gaming PC. One command on the server:

```bash
curl -fsSL https://raw.githubusercontent.com/SalemAbdullah30/Jarvis/main/scripts/install-linux.sh | sudo bash
```

Ubuntu 24.04 or newer, with Ollama. Then `jarvis status`. Full guide: [docs/LINUX_SERVER.md](docs/LINUX_SERVER.md).

---

<details>
<summary><b>More install options</b> (source code, screen help, Brave tabs)</summary>

#### From the source code (for developers)

1. Install [Git](https://git-scm.com), clone or download this repository, and unzip it.
2. Double-click **Setup JARVIS.cmd**. It also installs the .NET 10 SDK (through `winget`), builds JARVIS, runs the tests
   and starts it.
3. Next time, double-click **Start JARVIS.cmd**.

If the speech and voice files aren't all there (setup was skipped or stopped halfway), **Start JARVIS.cmd** lists
what's missing and asks before downloading it. Running **Setup JARVIS.cmd** again does the same: it adds only what's
missing.

#### Optional: the vision model

JARVIS does not download this by itself. Only pull it if you want screen help:

```
ollama pull qwen3-vl:8b
```

It is several gigabytes. Check the size on ollama.com before you pull it. The setup asks first.

#### Optional: the Brave extension

`scripts\setup-browser.ps1` sets up **JARVIS Tab Control** for Brave. It talks only to JARVIS on `127.0.0.1`.
Its permissions are described in [docs/SECURITY_REVIEW.md](docs/SECURITY_REVIEW.md).

</details>

<details>
<summary><b>Updates</b></summary>

**Portable or source ZIP:** download the newer ZIP, close JARVIS, then run:

```
powershell -ExecutionPolicy Bypass -File scripts\update-from-zip.ps1 -ZipPath "C:\Path\To\JARVIS.zip"
```

It backs up your settings to `data\backups\`, then copies the new files. It keeps `config\user-settings.json`,
`config\google-client.json`, `config\mcp.json`, `models`, `tools`, `data` and `logs`. Add `-DryRun` to see the list first.

**Cloned from Git:** say "update yourself" in JARVIS, or run `scripts\update.ps1`. It pulls only if the change is a
fast-forward, then builds and restarts.

JARVIS checks for a newer release about every ten minutes and tells you. Nothing is installed without your click or your "update yourself".

If you ran an earlier version, its `%LOCALAPPDATA%\SalemJarvis` folder moves to `%LOCALAPPDATA%\JARVIS` the first time
it starts. Files that JARVIS already has are never overwritten, and the old folder is kept if a file can't be moved.

</details>

<details>
<summary><b>Settings file</b></summary>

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

</details>

<details>
<summary><b>Uninstall</b></summary>

```
powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1
```

The script asks before each item. Personal data is removed by default: your conversation history and memory, voice
print, recordings and screenshots, the Google sign-in, the Brave token and the logs. Your settings and the downloaded
speech and voice files are kept by default, so a reinstall is quick. It also removes JARVIS's Windows startup entry.
It does not delete the program folder or Ollama. It tells you how to remove those and how to revoke Google access.
Add `-WhatIf` to see what it would remove, without changing anything.

</details>

<details>
<summary><b>Privacy in detail</b></summary>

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

</details>

<details>
<summary><b>More troubleshooting</b></summary>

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

#### Verify a download

In PowerShell, in the folder with the download:

```
Get-FileHash .\JARVIS.zip -Algorithm SHA256
```

Compare the result with the line for that file in `SHA256SUMS.txt`. They must match exactly.

</details>

<details>
<summary><b>FAQ</b></summary>

**Does it work without the internet?** Yes, for everything except the release check and the optional Google connection.

**Does it send my voice to a cloud service?** No. Recognition and voice run on your PC.

**Does it work on macOS or Linux?** No. It is for Windows 10 and 11.

**Can I use it without Brave?** Yes. Brave features are optional; apps, windows, files and media work without them.

**Will it play my games for me?** No. It does the things you ask for on the PC. For games with anti-cheat, "hands off" mode lets go of its input while the game runs.

**Why is the name "Sir" by default?** Until you set `owner_name`, that's what it uses. The welcome asks for your name.

**Where do I report a bug?** Use the [bug-report guide](docs/BUG_REPORTS.md). Remove anything personal from a log before
you send it.

</details>

<details>
<summary><b>Known limits</b></summary>

- **Not yet tested on Windows in this release:** a clean install and removal, the portable setup on a clean PC, the
  uninstall script, the first-run welcome on a live PC, real speech, voice and model downloads, and the microphone on
  different hardware.
- **Anti-cheat games:** "hands off" mode is designed not to touch anti-cheat software or game processes. A live test
  with an anti-cheat game is still pending. Do not assume a game is compatible until it has been tested.
- **Windows PowerShell 5.1:** the setup scripts are checked for 5.1 syntax by the tests, but they have not been run on 5.1 yet.
- **Brave extension:** it asks for permission one site at a time, only when you click. You can remove a site's permission at any time.

</details>

<details>
<summary><b>For developers</b></summary>

- `scripts\build.ps1` builds in Release and runs the C# tests.
- `tests\hud` runs the HUD welcome test in jsdom: `npm install`, then `node welcome-test.js ../../hud`.
- `tests\setup\run-setup-tests.ps1` runs the setup, update and packaging tests.
- `scripts\package.ps1` builds the portable folder, the ZIP, the source ZIP and `SHA256SUMS.txt`.
- `AGENTS.md` holds the rules for contributors: local first, no synthetic keyboard or mouse input, no focus stealing,
  protected paths, and no new models without approval.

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

</details>

## License

MIT. See [LICENSE](LICENSE).
