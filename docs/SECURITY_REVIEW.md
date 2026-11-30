# Security and privacy review: JARVIS 3.1.0 (beta)

This is a review of the code and config in this repository. It was done by reading the code, running the automated
tests, and recomputing the SHA-256 of the downloads listed in section 6. It is not a penetration test, and nothing in it
has been checked on a live Windows PC yet. Each finding says how it was checked. Items marked **NOT RUN** need a Windows
test that was not done in this review. The Windows test steps are in [WINDOWS_TEST_CHECKLIST.md](WINDOWS_TEST_CHECKLIST.md).

## Summary

| Area | Result | How it was checked |
|---|---|---|
| Local HUD server | Loopback only, a random key per launch, Host-header check | Code read; C# tests of the HUD rules pass |
| Browser bridge (Brave extension) | Loopback only, secret token; permission asked one site at a time | Code and manifest read; `node --check` on the scripts; **live Brave test NOT RUN** |
| Local AI (Ollama) | Accepted only on a loopback address | Code read; config validation test |
| Whisper and voice helpers | Bound to 127.0.0.1 | Code read |
| File moves, renames, recycling | Ask the owner first, then act | Tool descriptions and confirmation code read |
| Microphone recording | Last clip is **off by default** (`audio.save_last_clip` = false) | Config and C# default test |
| Wake word | Runs on the PC; paused during calls and recordings | Config and code read |
| Downloads from setup scripts | SHA-256 checked against pinned values | Hashes recomputed from the downloads; **Whisper model not verified** (Hugging Face unreachable); **Windows setup run NOT RUN** |
| Removal | Asks before each item; personal data removed by default; settings and models kept by default | Safety-check tests; run on a fake install under PowerShell 7; **Windows run NOT RUN** |
| Secrets and personal files | Git-ignored; never shipped in the package | Package test confirms none are shipped |
| Paid services | None needed for core features (local Ollama, whisper.cpp, sherpa-onnx, Kokoro, Piper) | Code and config search |
| GitHub Actions | Every action pinned to a full commit SHA | Test in the PowerShell suite; actionlint |
| Anti-cheat "hands off" | Designed not to touch anti-cheat games | Code read; **live test NOT RUN** |

## 1. Local network exposure

- **HUD server** (`src/Jarvis.App/Hud/HudServer.cs`, rules in `src/Jarvis.Core/Hud/Hud.cs`) listens on `127.0.0.1` only.
  Each launch makes a new 24-byte random key. Every API call must carry it in a custom header, which a web page in
  another tab cannot send without a CORS preflight that is never granted. The Host header must be `127.0.0.1` or
  `localhost`, which blocks DNS-rebinding attacks.
- **Browser bridge** (`src/Jarvis.App/Tools/BrowserBridge.cs`) listens on `127.0.0.1` only. The extension connects to
  `ws://127.0.0.1:<port>` with a secret token stored under `%LOCALAPPDATA%\JARVIS\browser\tokens`, not in the repository.
- **Ollama** (`ollama_url`) is validated in `JarvisConfig.Validate`: a non-loopback address is reported and refused.
- **Whisper server** is started with `--host 127.0.0.1`.
- **Google sign-in** uses a temporary listener on loopback only during sign-in.

The local listeners have **NOT RUN** port scans on a Windows PC.

## 2. Browser extension permissions

From `browser-extension/manifest.json` (version 1.11.0):

- `tabs`: reads the address and title of open tabs. Needed for tab control.
- `alarms`: timer for reconnecting to JARVIS.
- `scripting` (optional): runs scripts in a page. It is granted only for one site, when you ask.
- `optional_host_permissions` (`https://*/*`, `http://*/*`): this is how the extension can ask for a site at all. It does
  not grant anything by itself. Nothing is granted until you click the button for that site.

Change made for the beta (owner decision 2): the popup no longer has an "allow all sites" button. It shows the current
site, asks for that site only when you click, and can remove it. The request uses `permissions.request` for
`<site>/*`, and removal uses `permissions.remove`.

Remaining risk: the extension can still ask for any site, and a site you approve gets its scripts. The live Brave check
(the prompt appears only on click, and removal works) is **NOT RUN**.

## 3. Microphone and recordings

- Speech is recognised on the PC by whisper.cpp. This code does not send audio to a cloud speech service.
- `audio.save_last_clip` **defaults to `false`** (owner decision 1; `config/jarvis.json`, `JarvisConfig.SaveLastClip`).
  When you turn it on, the last turn is kept as `data\recordings\last.wav` and overwritten each time.
- Logs in `logs\` contain conversation text. The bug-report guide tells people to read a log before sending it.

## 4. Wake word and voice privacy

- The "Jarvis" wake word uses sherpa-onnx on the PC. The config describes it as local.
- `wake_word.pause_wake_word` (default true) stops listening for "Jarvis" while another app uses the microphone, such as
  a call or a recording. Push-to-talk still works. This uses Windows' own microphone-privacy records and was **NOT
  verified** on a PC during a live call.
- The optional voice check records a voiceprint and ignores other voices for "Jarvis" and conversation turns. The
  voiceprint is stored in `data\voiceprint.json`. Its accuracy was **NOT tested** on real hardware.

## 5. Actions that change files or the PC

- Moving, renaming, or recycling a file, and tidying the Desktop, waits for your "yes" (`JarvisApp.Files.cs`,
  `JarvisApp.Desktop.cs`). The persona file forbids claiming a move happened before it did.
- Tools carry a risk level (`Risk.Read`, `Risk.Change`, ...). Read tools cannot change anything.
- File operations were **NOT tested** on Windows in this review.

## 6. Downloads and dependencies

Setup scripts download the speech, voice and speaker files, sherpa-onnx, Piper and whisper.cpp. Each file is checked
against a pinned SHA-256 (or the digest GitHub publishes for it) before it is kept, and a file that fails is deleted.
The setup asks before any large download.

The hashes below were recomputed in this review from the downloaded files:

| File | Pinned SHA-256 (first characters) | Recomputed here |
|---|---|---|
| sherpa-onnx v2.0.3, Windows x64 shared runtime | `dd1eea0b...` | matches |
| Kokoro int8 voices (English parts, `kokoro-int8-multi-lang-v1_0`) | `72c34723...` | matches |
| Kokoro full voices (`kokoro-multi-lang-v1_0`) | `60703707...` | matches |
| Keyword spotting (`kws-zipformer-gigaspeech-3.3M`) | `f170013b...` | matches |
| Speaker model (wespeaker ResNet34) | `e9848563...` | matches |
| Voice activity detection (Silero VAD) | `9e2449e1...` | matches; **newly pinned** |
| Piper 2023.11.14-2, Windows x64 | `f3c58906...` | matches |
| whisper.cpp b5454, Windows x64 zip | GitHub's published digest `6ba69e34...` | matches |
| Whisper model `ggml-small.en.bin` | looked up from Hugging Face at run time | **NOT verified**: Hugging Face was unreachable here, and the checksum comes from the same host as the file, so it is not independent. It needs one verified download on Windows, then a fixed pin. |

**NOT RUN:** the setup scripts themselves were not run on Windows, so the download-and-check path is untested there.

## 7. Secrets and personal data

- `.gitignore` excludes `config/user-settings.json`, `config/google-client.json`, `config/mcp.json`, `data/`, `logs/`,
  `models/`, `tools/`, and `patches/`. The package script refuses to ship any of them, and the package test checks this.
- The history audit (earlier in this release) found no private file, log, token, or model committed to Git.
- The owner's name and private acquaintances' names were removed from code, tests and the config comments. The owner's
  name is now a runtime setting (`owner_name`). The word "Salem" in the code and in `config/persona.md` is a placeholder
  that `Owner.Fill` replaces with `owner_name` (or "Sir") before any text reaches the model or the speaker.
- Still present, by owner decision: the copyright line in `LICENSE`, and the repository name `SalemAbdullah30/Jarvis`
  (the update check uses it).
- **Folder rename (owner decision 3):** `%LOCALAPPDATA%\SalemJarvis` is now `%LOCALAPPDATA%\JARVIS`. On first start the app
  (`LocalFolders.Migrate`) and the setup scripts (`Move-LegacyFolder`) move the old folder. Nothing is overwritten: a file
  JARVIS already has is never replaced, and if the folder cannot be moved, the missing files are copied and the old
  folder is kept. The browser token moves with the folder, so the Brave extension keeps working. Tests: four C# tests
  and four PowerShell tests (temporary folders only). **NOT RUN** on a real upgrade from 3.0.
- Internal names that are **not** renamed: the single-instance mutex `Local\SalemJarvisV3`, and the startup entry
  `SalemJarvisV3`. Changing them is a small follow-up. The uninstall script removes the startup entry under both names.

## 8. Anti-cheat

JARVIS's "hands off" mode (`gaming.hands_off`, default on) does the following when a game with anti-cheat is running:
it removes raw-input registration, releases global shortcuts and the clipboard hook, and disables the wake word. It does
not inject into, read, or modify any game process, and it does not touch anti-cheat software.

**NOT RUN:** a live test with an anti-cheat game. Until that test passes, do not claim compatibility with any
anti-cheat title.

## 9. Removal

`scripts\uninstall.ps1` asks before each item.

- **Removed by default:** conversation history and memory, the voice print, recordings, screenshots and speech files,
  the Google sign-in token, the Brave token and extension copy, the logs, and the old `SalemJarvis` folder.
- **Kept by default:** `config\user-settings.json` (name, microphone, voice) and the downloaded `models` and `tools`
  folders. A reinstall does not need to download them again.
- It removes JARVIS's Windows startup entries (`SalemJarvisV3` and `JARVIS`).
- It does **not** delete the program folder (the script cannot delete the folder it runs from) or Ollama and its model.
  It prints the steps for those, for revoking Google access, and for removing the Brave extension.
- Every path is checked before it is removed: it must be inside the JARVIS folders, and the program folder is never a
  target. `-WhatIf` lists the plan without changing anything.

Tested: the plan and the path check have unit tests. The script ran with defaults on a fake install under PowerShell 7
on Linux (personal data removed, settings and models kept, program files untouched). The Windows registry step and a
run on a real install are **NOT RUN**.

## 10. Windows PowerShell 5.1

The setup, update, package and uninstall scripts are written for Windows PowerShell 5.1 and PowerShell 7. The test
suite checks them statically: they parse, they are ASCII only, and they contain no PowerShell 7-only syntax or
parameters (no ternary operator, no `&&` or `||`, no `??` or `?.`, no `-AsHashtable`, no `-SkipHttpErrorCheck`, no
`ForEach-Object -Parallel`, no `$PSStyle`, no `-AsByteStream`, `Join-Path` with two parts, and `-UseBasicParsing` on
`Invoke-WebRequest`). **NOT RUN** on Windows PowerShell 5.1 yet.

## 11. Decisions

Approved by the owner on 2026-11-30:

1. `save_last_clip` default `false`. **Done.**
2. Browser extension limited to one site at a time, requested on click. **Done** (manifest 1.11.0).
3. `SalemJarvis` renamed to `JARVIS` with a safe migration. **Done.**
4. Keep the copyright name in `LICENSE` and the repository name. **Kept.**
5. Keep automatic speech thread detection (`speech.threads` = 0). **Kept.**
6. Keep "Sir" as the default greeting. **Kept.**
7. Fix the update check for portable and ZIP copies without Git. **Done** (latest GitHub release, when `updates.check` is on).
8. Pin and verify the VAD model SHA-256. **Done** (also pinned: keyword spotting and the full Kokoro voices).
9. Pin GitHub Actions to full commit SHAs. **Done.**
10. Remove the placeholder screenshots and video. **Done.** The owner's captures were reviewed and none can be used as they are (see below).
11. Approved downloads for verification. **Done** for the files above. Hugging Face was unreachable, so the Whisper model was not checked.
12. Windows x64 portable package and beginner setup. **Scripts done. The `.exe` and ZIP were not built here** (see the release notes).
13. Windows PowerShell 5.1 support. **Static checks only.**
14. Clean install, update and removal preserve privacy and settings. **Done in the scripts and tests**, live runs NOT RUN.
15. No paid AI subscriptions or API keys for core features. **Checked.** The optional Google features need your own free
   Google OAuth client (see `docs/GOOGLE_SETUP.md`).

Open, needing the owner:

- **Screenshots:** the 10 captures in `data\screenshots` were reviewed and are not suitable for the public README. They show
  chat histories with personal project names, a game library with account and friend names, a PowerShell window with a
  GitHub account name, and the desktop. None shows the JARVIS window. Please capture the HUD home screen, the first-run
  welcome and the settings page, with no personal content visible, and send them. Nothing has been published from them.
- **Demonstration video:** the file was not found in the repository. Please share it or a link. It is not added yet.
- **Whisper model pin:** needs one verified download on Windows (see section 6).
- **Persona wording:** `config/persona.md` uses "his" for the owner. The model may use these pronouns for other owners.
  Check on a live test and decide whether to make the pronouns neutral.
- **Internal names:** the mutex and startup-entry names (section 7).
