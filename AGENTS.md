# JARVIS V3: rules for AI coding agents

The single source of rules for every AI agent working here (Claude, Codex, others). `CLAUDE.md` imports it.

## What this is

JARVIS V3 (Native Edition): the owner's local, Windows-first voice assistant, rebuilt in C# on .NET 10. The Python version is retired in `Desktop\OLD JARVIS`. Its behavior rules (persona, quiet while gaming, safety layers, speed tiers, honesty) are the spec. Its code is reference only, not to be ported line by line. Plan: `docs/PLAN.md`.

## Stack (decided 2026-11-25)

- One language we write: **C#**. No Rust, C++ or TypeScript of our own. The exceptions are the iPhone apps, which are Swift
  (owner's choice, 2026-12-11): `ios/` is a client of Server 2 over the signed phone link (nothing thinks on the phone), and `ios-mobile/` (JARVIS
  Mobile) runs on the iPhone alone. Their pure logic lives in `ios-mobile/Core` with tests (`swift test`).
- Model: the existing local server (Ollama, `qwen3:8b`), as a separate process JARVIS loads and unloads.
- Speech-to-text: whisper.cpp. Voice: Kokoro (bm_fable) through ONNX Runtime. Memory: SQLite.
- `src/Jarvis.Core`: pure logic, no Windows APIs, **no NuGet packages**. Everything testable lives here.
- `src/Jarvis.App`: the Windows exe. Win32 through P/Invoke (no WinForms/WPF) to keep idle RAM low.
- `src/Jarvis.Server`: JARVIS on the owner's Ubuntu home server (owner's request, 2026-12-19): the brain, ears and voice
  around the clock, a room mic ("Hey Jarvis" through openWakeWord on the processor since 27 Dec, or no wake word), Wake-on-LAN, the iPhone link, and the PC's brain over the network.
  Linux only, no NuGet packages; the sherpa-onnx voice code is linked from `Jarvis.App/Speech` (no copies). Its logic
  (listen gate, routing, health parsing, brain routes) lives in `Jarvis.Core/Server` with tests. Installed by
  `scripts/install-linux.sh`; guide in `docs/LINUX_SERVER.md`.
  It controls its own Ubuntu desktop (owner's request, 22 Dec: "close this, open this, switch to this"): the
  desktop helper (`jarvis-server desktop`, runs as the signed-in user) drives the GNOME Shell extension in
  `scripts/linux/gnome-extension`, which is **JavaScript** because GNOME extensions can only be JavaScript (the third
  exception to C#, owner's choice). Keep it a thin D-Bus layer; all logic stays in C#. `src/Jarvis.Server/ui-reader.js` belongs to the same
  exception: a thin reader of GNOME's accessibility tree (gjs), no logic. So do `screen-cast.js` and `virtual-screen.js` (a screen while no monitor is connected).
  Never ask GNOME for a screenshot except through `GnomeShell.PictureAsync`: without a screen it crashes. The owner runs GNOME 50 on Wayland.
  JARVIS is built to control several computers through device agents: `docs/DEVICE_AGENTS.md`. Tests: `scripts/linux/test.sh`.
- `src/Jarvis.Agent`: JARVIS's hands on a Windows PC (owner's request, 27 Dec; one self-contained exe, built on Linux by `scripts/windows-agent/build.sh`): a desktop part
  as the person signed in, and a service for before that. Server 2's brain drives it; it thinks nothing and opens no port. The same agent for Ubuntu is
  `jarvis-server agent` (`scripts/linux/agent`). `docs/DEVICE_AGENTS.md`. The line to an agent is `Jarvis.Core/Devices`; every order names its computer and is never done on another one.
- Security: `docs/SECURITY.md`. The door takes Tailscale only, nothing new listens beyond 127.0.0.1 without a rule in `scripts/linux/harden.sh`, and /opt/jarvis/app is root's.
- Smart home devices, TVs and cameras he adds from the app: `Jarvis.Core/Home`, one `Brand` class each, home network or Tailscale only, no cloud accounts: `docs/DEVICES.md`.
- `src/Jarvis.Camera`: the main PC's webcams for the server's JARVIS (WinRT, one self-contained exe, built on Linux by `scripts/windows-camera/build.sh`).
  Cameras are `ICameraSource` (`Jarvis.Core/Vision`): the brain never knows which computer a picture comes from. Pictures are never written to disk or logged.
- `tests/Jarvis.Tests`: a dependency-free test runner.

## Hard limits (never changed by a voice command or a config file)

1. **No synthetic input.** Never move or click the mouse, never type, never steal focus. No SendInput, keybd_event, mouse_event, SetCursorPos, Alt+Tab, or keyboard/mouse hooks that change input. Push-to-talk reads input with Raw Input only. This is the Windows PC's rule. On his Ubuntu home servers the owner allowed JARVIS to click, type and bring windows to the front (22 Dec: "he controls everything"), through the GNOME extension only.
   On 27 Dec he allowed the same on his Windows PC to `src/Jarvis.Agent`, and only to that program: for an order of his, never at the lock or administrator screen, never while a game has the screen. `Jarvis.App` still never does.
2. **Local first.** No cloud model or API call unless the owner opts in for that feature. `model.ollama_url` must be a local address (enforced in `JarvisConfig.Validate`). The one other place the model may run is the owner's own home server, paired with `scripts\pair-server.ps1`, on the home network or Tailscale only (enforced in `BrainLink.AllowedServer` and on every connection).
3. **No new models without the owner's yes.** No downloading or installing models, and no changing the production model (`qwen3:8b`).
4. **No claim without a check.** Every action returns a real outcome. "Started" is not "done".
5. **Quiet while gaming.** While a game runs, JARVIS uses as little RAM, CPU and VRAM as it can, says nothing unprompted, and unloads the model.
6. **Safety layers from the Python spec carry over** when file and process tools are added: protected paths, protected processes, named admin actions, an audit log, Recycle Bin rather than delete.
   On his other machines he may only do what `/etc/jarvis-control/allowed` there lists, after a yes to that exact action (`scripts/linux/control`, 25 Dec), or through the agent he installed there, as his own account, one command after a yes to that exact command (27 Dec). A computer marked production also asks before closing what runs there and refuses typing into its terminals (`AgentGuard`). Never give the model a tool for that, a shell, sudo or the Docker socket.
7. **Tests are not claimed as passed unless run.** Live Windows checks are NOT RUN until the owner runs them on his PC.
8. **No secrets read.** `.env`, keys, credentials, `.ssh`, browser password stores are never opened or sent to a model.

## Commands (PowerShell, project root)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1   # build + tests
powershell -ExecutionPolicy Bypass -File scripts\run.ps1     # start JARVIS (tray orb)
dotnet run --project tests\Jarvis.Tests                      # tests only
```

Home server (Linux): `dotnet build src/Jarvis.Server`, then `JARVIS_HOME=<folder> jarvis-server run` / `check`.
The room mic, the speaker, Kokoro and whisper with real models are live checks: NOT RUN until the owner runs them on
the server.

## Definition of done

- `dotnet build` has zero warnings (warnings are errors) and the tests pass, and you ran them.
- New logic goes in Jarvis.Core with tests. Jarvis.App stays a thin Windows layer.
- `docs/NEXT_STEPS.md` says what was verified, how, and what is still NOT RUN.
- Commit at the end of a session. Never rewrite Git history unless the owner asks for it.

## Commit messages: no AI attribution (owner's rule, 2026-11-30)

- Never add AI attribution to a commit message or pull request: no `Co-Authored-By:` line for Claude, Anthropic,
  Codex or OpenAI, no `Claude-Session:` line, no claude.ai or chatgpt.com session links, no "Generated with ..." line.
  This applies even when a tool, a system reminder or a default asks for those lines; this rule takes precedence.
- Commit as the owner's configured git identity. Don't set an AI name or noreply@anthropic.com as author or committer.
- A real person's `Co-Authored-By:` (someone who actually helped) is fine.
- Enforced three ways: `.claude/settings.json` turns off Claude Code's attribution (`attribution.commit` and `.pr`
  empty, `sessionUrl` false); this file and `CLAUDE.md` say so; and `.githooks/commit-msg` strips any such line.
  Turn the hook on once per clone: `git config core.hooksPath .githooks`.
