# Windows test checklist: JARVIS 3.1.0 beta

Some parts of JARVIS need a real Windows PC: the microphone, speech and voice files, the Windows PowerShell 5.1 runs,
the Brave extension, the installer steps, and games. These steps were **NOT RUN** when this release was prepared.
Please run them on a clean Windows 10 or 11 (64-bit) account, and write down what you saw. Do not skip a step
because it seems minor.

Record for each run: Windows version, processor, memory, graphics card, the JARVIS version (from `VERSION.txt`), and
pass, fail or "not tested".

## 1. Before you start

- [ ] A clean Windows account, or a virtual machine, with no earlier JARVIS folders. Check that
      `%LOCALAPPDATA%\JARVIS` and `%LOCALAPPDATA%\SalemJarvis` do not exist.
- [ ] Have a working microphone plugged in. Brave is optional.
- [ ] About 12 GB free disk space on the drive that holds the folder.

## 2. Download and check

- [ ] Download `JARVIS-3.1.0-win-x64.zip` and `SHA256SUMS.txt`.
- [ ] In PowerShell, in the download folder: `Get-FileHash .\JARVIS-3.1.0-win-x64.zip -Algorithm SHA256`. The hash matches
      the line in `SHA256SUMS.txt` exactly.
- [ ] Extract the ZIP to a folder in Documents (not a system folder). The folder contains `JARVIS.exe`,
      `Setup JARVIS.cmd`, `Start JARVIS.cmd`, `scripts\` and `README.md`.

## 3. Setup from the portable folder

- [ ] Double-click `Setup JARVIS.cmd`. The window shows the PC check and the hardware tier.
- [ ] The build step says "Not needed" (portable copy). No .NET SDK is installed or requested.
- [ ] Each install or download asks first. Answer **no** to Ollama once: setup stops with a clear message. Run
      setup again and answer yes. Nothing is installed without a yes.
- [ ] Ollama installs with winget (Windows may ask for permission). The chat model `qwen3:8b` downloads after a yes.
- [ ] The speech and voice files download and each one reports "checks out" or "downloaded and verified".
- [ ] Setup starts JARVIS and writes `logs\setup-<date>.log`.
- [ ] Run `Setup JARVIS.cmd` a second time. Finished steps are skipped and nothing is downloaded again.
- [ ] Setup run with a deliberately wrong file or a dropped connection: it says the checksum failed or the download
      stopped, keeps nothing, and tells you what to do.

## 4. First-run welcome

- [ ] The welcome asks for your name, microphone, voice and push-to-talk key, one step at a time.
- [ ] Skipping the name leaves the greeting as "Sir".
- [ ] The microphone list shows the Windows default and every microphone that Windows sees.
- [ ] The voice preview plays for Kokoro and for Piper.
- [ ] Pressing a key in the push-to-talk step records it. Skipping keeps Mouse 5.
- [ ] The welcome does not come back after you finish it.

## 5. Talking to JARVIS

- [ ] Hold the push-to-talk key, say a short sentence, and release it. JARVIS replies out loud.
- [ ] The wake word "Jarvis" works with the voice check on and off. Note any false wake-ups.
- [ ] Quit Ollama, then ask a question. JARVIS says Ollama is not running, and does not hang. Start Ollama again.
- [ ] Ask it to play a video or a song on the PC, then to pause it. Pause works in Windows Media Player.
- [ ] Ask it to open a folder, an app and a website. Ask it to move a file: it waits for your yes and does nothing before.

## 6. Speed and memory

- [ ] After a restart, note the memory used by `JARVIS.exe` in Task Manager. Wait 10 minutes with nothing running.
      Note it again. Record both values. This is the idle memory figure for this release.
- [ ] Ask three questions. Note how long the first and the third reply take. Record the values.
- [ ] Speech threads are set to automatic (`speech.threads` = 0).

## 7. Microphone

- [ ] With `audio.microphone_name` empty, JARVIS uses the Windows default microphone.
- [ ] Pick another microphone in the welcome or settings and check that it is used.
- [ ] `audio.save_last_clip` is `false` after a fresh install: `data\recordings\last.wav` is not created.
- [ ] With `save_last_clip` set to true, `last.wav` is created and overwritten on the next turn.

## 8. Brave tab control (optional)

- [ ] Run `scripts\setup-browser.ps1`. It creates a token and an extension folder under `%LOCALAPPDATA%\JARVIS\browser`.
- [ ] In Brave, `brave://extensions`, developer mode on, "Load unpacked" on the folder the script names. The extension loads.
- [ ] The extension does **not** ask for access to all sites when it loads. The popup has no "allow all sites" button.
- [ ] On a site, click the permission button in the popup. Only that site is granted. The prompt appears only after a click.
- [ ] Remove that site's permission. JARVIS can no longer read tabs on that site.
- [ ] JARVIS lists and switches tabs after the extension connects. Note any problem.

## 9. Updates

- [ ] With `updates.check` true, the release check says you have the latest release, or names a newer release. It
      never downloads or installs anything by itself.
- [ ] With `updates.check` false, JARVIS makes no release check.
- [ ] `scripts\update-from-zip.ps1 -ZipPath <new zip> -DryRun` lists the files it would copy and does not copy them.
- [ ] Run it for real with the same ZIP. Your `config\user-settings.json`, `models`, `tools`, `data` and `logs` are kept,
      a backup is written to `data\backups\`, and JARVIS starts after the update.

## 10. Upgrade from the old folder name

- [ ] On a PC that has `%LOCALAPPDATA%\SalemJarvis`, start JARVIS (or run `setup-browser.ps1`). The folder moves to
      `%LOCALAPPDATA%\JARVIS`, and the message says what was moved or copied.
- [ ] The Brave token still works after the move (the extension connects without a new setup).
- [ ] If a file is open in another program during the move, the old folder is kept and nothing is overwritten.

## 11. Removal

- [ ] `scripts\uninstall.ps1 -WhatIf` lists the items and changes nothing.
- [ ] Run `scripts\uninstall.ps1`. Answer the questions. Check that the personal data is removed and the settings and
      models are kept, as the defaults say.
- [ ] The startup entry (`SalemJarvisV3` or `JARVIS`) is gone under `HKCU\...\Run`.
- [ ] After removal, revoke JARVIS's Google access at https://myaccount.google.com/permissions, and remove the Brave
      extension, as the script says.
- [ ] Delete the program folder by hand. Ollama and its model stay, unless you remove them.

## 12. Windows PowerShell 5.1

- [ ] Open **Windows PowerShell** (5.1, not PowerShell 7). Run `powershell -ExecutionPolicy Bypass -File tests\setup\run-setup-tests.ps1`
      from a source checkout. Every line says PASS.
- [ ] Run `scripts\setup.ps1 -CheckOnly` from the portable folder. It shows the PC check and changes nothing.
- [ ] Run `scripts\setup-browser.ps1` and `scripts\setup-voice.ps1` on 5.1. Both finish without errors.

## 13. Portable exe on a PC without the .NET SDK

- [ ] On a PC with no .NET SDK, double-click `Start JARVIS.cmd`. JARVIS starts without asking for a runtime.

## 14. Anti-cheat "hands off" (NOT RUN; do not claim compatibility until this passes)

- [ ] Only with a game you choose, and only if you accept the risk. Do not modify or inject into the game or its anti-cheat.
- [ ] Start the game. Note whether JARVIS released input and the microphone (the HUD shows hands-off mode).
- [ ] Play for 10 minutes. Note any kick, warning or error from the game or its anti-cheat, with the time.
- [ ] Quit the game. Check that push-to-talk and the wake word come back.

## 15. Whisper model checksum (NOT RUN)

- [ ] `scripts\setup-speech.ps1` downloads `ggml-small.en.bin` from Hugging Face. Record its SHA-256
      (`Get-FileHash models\ggml-small.en.bin -Algorithm SHA256`) and the value on its Hugging Face page.
      Send both to the maintainer. Do not change the script yourself.

## 16. Screenshots for the README (owner)

- [ ] Capture the HUD home screen, the welcome and the settings page. Crop out the desktop, other windows, chat
      histories, account names and file names. Send the images. Nothing is published from unreviewed captures.

## Before sharing a log

Logs in `logs\` contain conversation text. Read the log, remove anything personal, then send it. See
[BUG_REPORTS.md](BUG_REPORTS.md).
