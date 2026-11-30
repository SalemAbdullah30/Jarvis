# JARVIS V3: rules for AI coding agents

The single source of rules for every AI agent working here (Claude, Codex, others). `CLAUDE.md` imports it.

## What this is

JARVIS V3 (Native Edition): the owner's local, Windows-first voice assistant, rebuilt in C# on .NET 10. The Python version is retired in `Desktop\OLD JARVIS`. Its behavior rules (persona, quiet while gaming, safety layers, speed tiers, honesty) are the spec. Its code is reference only, not to be ported line by line. Plan: `docs/PLAN.md`.

## Stack (decided 2026-11-25)

- One language we write: **C#**. No Rust, C++ or TypeScript of our own.
- Model: the existing local server (Ollama, `qwen3:8b`), as a separate process JARVIS loads and unloads.
- Speech-to-text: whisper.cpp. Voice: Kokoro (bm_fable) through ONNX Runtime. Memory: SQLite.
- `src/Jarvis.Core`: pure logic, no Windows APIs, **no NuGet packages**. Everything testable lives here.
- `src/Jarvis.App`: the Windows exe. Win32 through P/Invoke (no WinForms/WPF) to keep idle RAM low.
- `tests/Jarvis.Tests`: a dependency-free test runner.

## Hard limits (never changed by a voice command or a config file)

1. **No synthetic input.** Never move or click the mouse, never type, never steal focus. No SendInput, keybd_event, mouse_event, SetCursorPos, Alt+Tab, or keyboard/mouse hooks that change input. Push-to-talk reads input with Raw Input only.
2. **Local first.** No cloud model or API call unless the owner opts in for that feature. `model.ollama_url` must be a local address (enforced in `JarvisConfig.Validate`).
3. **No new models without the owner's yes.** No downloading or installing models, and no changing the production model (`qwen3:8b`).
4. **No claim without a check.** Every action returns a real outcome. "Started" is not "done".
5. **Quiet while gaming.** While a game runs, JARVIS uses as little RAM, CPU and VRAM as it can, says nothing unprompted, and unloads the model.
6. **Safety layers from the Python spec carry over** when file and process tools are added: protected paths, protected processes, named admin actions, an audit log, Recycle Bin rather than delete.
7. **Tests are not claimed as passed unless run.** Live Windows checks are NOT RUN until the owner runs them on his PC.
8. **No secrets read.** `.env`, keys, credentials, `.ssh`, browser password stores are never opened or sent to a model.

## Commands (PowerShell, project root)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1   # build + tests
powershell -ExecutionPolicy Bypass -File scripts\run.ps1     # start JARVIS (tray orb)
dotnet run --project tests\Jarvis.Tests                      # tests only
```

## Definition of done

- `dotnet build` has zero warnings (warnings are errors) and the tests pass, and you ran them.
- New logic goes in Jarvis.Core with tests. Jarvis.App stays a thin Windows layer.
- `docs/NEXT_STEPS.md` says what was verified, how, and what is still NOT RUN.
- Commit at the end of a session. Never rewrite Git history.
- Commit messages never include a session link (no `Claude-Session:` line or any claude.ai/chat URL): the repo is
  public and the owner doesn't want his chats linked. A `Co-Authored-By:` line is fine.
