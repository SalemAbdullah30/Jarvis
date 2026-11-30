# Security and privacy review: JARVIS 3.1.0 (beta)

This is a review of the code and config in this repository, done by reading the code and running the automated tests.
It is not a penetration test, and nothing in it has been checked on a live Windows PC yet. Each finding says how it was
checked. Items marked **NOT RUN** need a Windows test or a download that was not done in this review.

## Summary

| Area | Result | How it was checked |
|---|---|---|
| Local HUD server | Loopback only, a random key per launch, Host-header check | Code read; C# tests of the HUD rules pass |
| Browser bridge (Brave extension) | Loopback only, secret token required | Code read; extension manifest read |
| Local AI (Ollama) | Accepted only on a loopback address | Code read; config validation test |
| Whisper and voice helpers | Bound to 127.0.0.1 | Code read |
| File moves, renames, recycling | Ask the owner first, then act | Tool descriptions and confirmation code read |
| Microphone recording | **Default saves the last clip to disk** (see Decisions) | Config read |
| Wake word | Runs on the PC; paused during calls and recordings | Config and code read |
| Downloads from setup scripts | SHA-256 checked against pinned values | Code read; **pinned values NOT re-verified** |
| Secrets and personal files | Git-ignored; history audit found none committed | Earlier history audit; package test confirms none are shipped |
| Anti-cheat "hands off" | Designed not to touch anti-cheat games | Code read; **live test NOT RUN** |

## 1. Local network exposure

- **HUD server** (`src/Jarvis.App/Hud/HudServer.cs`, rules in `src/Jarvis.Core/Hud/Hud.cs`) listens on `127.0.0.1` only.
  Each launch makes a new 24-byte random key. Every API call must carry it in a custom header, which a web page in
  another tab cannot send without a CORS preflight that is never granted. The Host header must be `127.0.0.1` or
  `localhost`, which blocks DNS-rebinding attacks.
- **Browser bridge** (`src/Jarvis.App/Tools/BrowserBridge.cs`) listens on `127.0.0.1` only. The extension connects to
  `ws://127.0.0.1:<port>` with a secret token stored in a file under `%LOCALAPPDATA%`, not in the repository.
- **Ollama** (`ollama_url`) is validated in `JarvisConfig.Validate`: a non-loopback address is reported as a problem.
- **Whisper server** is started with `--host 127.0.0.1`.
- **Google sign-in** uses a temporary listener on loopback only during sign-in.

Automated tests cover the HUD host and key rules. The local listeners have **NOT RUN** port scans on a Windows PC.

## 2. Browser extension permissions

From `browser-extension/manifest.json` (version 1.10.2):

- `tabs`: the extension can read the address and title of every open tab. This is needed for tab control.
- `alarms`: timers for reconnecting.
- `scripting` (optional): runs scripts in a page, only when granted.
- Optional host permissions include `https://*/*` and `http://*/*`. The extension can ask for access to any site. The
  manifest does not show whether it asks per site at the moment of use, and that was **NOT verified** here.

**Recommendation before public release:** keep the permissions as small as possible, and check in Brave that every
host permission is requested only when a command needs it.

## 3. Microphone and recordings

- Speech is recognised on the PC by whisper.cpp. Nothing is sent to a cloud speech service by this code.
- **`audio.save_last_clip` defaults to `true`** (`config/jarvis.json`, `JarvisConfig.SaveLastClip`). The last turn is
  kept as `data\recordings\last.wav` and overwritten each time. It is useful for checking the microphone, but it means
  a private conversation is kept on disk until the next one. See Decisions.
- Logs in `logs\` contain conversation text. The bug-report guide tells people to read a log before sending it.

## 4. Wake word and voice privacy

- The "Jarvis" wake word uses sherpa-onnx on the PC. The config describes it as local.
- `wake_word.pause_wake_word` (default true) stops listening for "Jarvis" while another app uses the microphone, such as
  a call or a recording. Push-to-talk still works. This uses Windows' own microphone-privacy records and was **NOT
  verified** on a PC during a live call.
- The optional voice check records a voiceprint and ignores other voices for "Jarvis" and conversation turns. The
  voiceprint is stored locally. Its accuracy was **NOT tested** on the owner's hardware.

## 5. Actions that change files or the PC

- Moving, renaming, or recycling a file, and tidying the Desktop, waits for the owner's "yes" (`JarvisApp.Files.cs`,
  `JarvisApp.Desktop.cs`). Tool descriptions say so, and the persona file forbids claiming a move happened before it
  did.
- Tools carry a risk level (`Risk.Read`, `Risk.Change`, ...). Read tools cannot change anything.
- File operations were **NOT tested** on Windows in this review.

## 6. Downloads and dependencies

- Setup scripts download the Whisper model, sherpa-onnx, the Kokoro and speaker models, and Piper. Each has a pinned
  SHA-256 (or a checksum from the source's own metadata). The setup asks before any large download.
- **NOT RUN:** the pinned values were not recomputed from the downloads in this review, because that means large
  downloads. Run `scripts\setup-speech.ps1`, `setup-kokoro-wake.ps1` and `setup-voice.ps1` once on Windows and confirm
  each checksum check passes.
- The sherpa VAD model's SHA-256 is printed "for the record" but is **not pinned**, so a change to that file would not be
  caught. This should be pinned before release.

## 7. Secrets and personal data

- `.gitignore` excludes `config/user-settings.json`, `config/google-client.json`, `config/mcp.json`, `data/`, `logs/`,
  `models/`, `tools/`, and `patches/`. The package script (`scripts/package.ps1`) refuses to ship any of them, and the
  package test checks this.
- The history audit found no private file, log, token, or model committed to Git.
- The owner's name and private acquaintances' names were removed from code comments, tests, and docs in this review.
  The owner's name is now a runtime setting (`owner_name`), and "Salem" in the code is a placeholder that is replaced
  when JARVIS speaks or shows text.
- Still present, by decision: `LICENSE` (copyright line), the repository name `SalemAbdullah30/Jarvis` (the update
  checker uses it), and the folder name `%LOCALAPPDATA%\SalemJarvis` (the browser token and the voice-model
  location). See Decisions.

## 8. Anti-cheat

JARVIS's "hands off" mode (`gaming.hands_off`, default on) does the following when a game with anti-cheat is running:
removes raw-input registration, releases global shortcuts and the clipboard hook, and disables the wake word. It does
not inject into, read, or modify any game process, and it does not touch anti-cheat software.

**NOT RUN:** a live test with an anti-cheat game (for example Call of Duty). Until that test passes, do not claim
compatibility with any anti-cheat title.

## Decisions for the owner before the beta

1. **`save_last_clip`**: change the default to `false`, so nothing is kept on disk unless the owner turns it on.
2. **Browser-extension host access**: decide whether to keep `https://*/*` as an optional host permission.
3. **`SalemJarvis` folder name**: rename to `JARVIS` for new installs, with a one-time move of the existing token and
   voice models, or keep it.
4. **`LICENSE` copyright line** and the repository name: keep as they are, or change for a public project.
5. **Pin the VAD model checksum** in `setup-kokoro-wake.ps1`.
