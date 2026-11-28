# JARVIS V3 — Native Edition (plan)

Status: started 2026-11-25. The Python version is retired. Its folder was renamed to `Desktop\OLD JARVIS`; V3 lives in a new `Desktop\Jarvis`. The behavior rules from the Python version (persona, quiet-while-gaming, safety, speed tiers, honesty) carry over as the spec. The Python code does not.

## Stack decision (the owner chose one main language)
- **C# on .NET 10 (LTS)** for everything we write: core, Windows control, push-to-talk, tray, HUD, memory.
- **No C++ AI engine of our own.** The model runs in an existing native server (Ollama now; llama.cpp server is an option) as a separate process that JARVIS loads and unloads.
- **Speech-to-text:** whisper.cpp (native). Needs a ggml model download, which waits for the owner's approval.
- **Voice:** Kokoro (bm_fable) through ONNX Runtime. Also needs a model download and approval.
- **Memory:** SQLite.
- Rejected: Rust + C++ + C# + TypeScript. Four toolchains and cross-process plumbing for one developer, with no real memory saving. The RAM and VRAM cost is the model, Whisper and TTS, not the host language.

## Projects
- `src/Jarvis.Core` (net10.0, no Windows APIs, no packages): config, push-to-talk state machine, key names, Raw Input parsing, silence detection, performance modes, game detection, Ollama client, WAV and chimes, tray orb drawing.
- `src/Jarvis.App` (net10.0 WinExe, Windows only): tray icon, Raw Input listener, microphone (waveIn), sounds, game watcher. Win32 through P/Invoke, no WinForms/WPF, to keep idle RAM low.
- `tests/Jarvis.Tests`: dependency-free test runner (`dotnet run`), runs on Windows and Linux.

## Push-to-talk (the owner's request)
- Any key or mouse button, set in `config/jarvis.json` (`push_to_talk.key`). Default: `XButton2` (mouse forward side button).
- Modes: `toggle` (tap to start, tap again or stop talking to end) and `hold` (talk while held). Default: toggle.
- Read through Raw Input with RIDEV_INPUTSINK: JARVIS only listens. The key still reaches the game, and nothing is ever pressed or clicked (no synthetic input).
- Auto-stop on silence (default 1.5 s after speech), give up after 8 s with no speech, hard cap 30 s.
- Short start and stop chimes. The first 250 ms after the start chime don't count as speech.
- The wake word ("Jarvis" / "Okay, stand by") stays as an optional second way in, added with speech-to-text.

## Performance modes
| | Standby | Gaming | Normal | Maximum AI |
|---|---|---|---|---|
| Push-to-talk / voice | on | on | on | on |
| Windows control | on | on | on | on |
| HUD | off | off | on | on |
| Local model | unloaded; loaded per request, unloaded after | same as Standby | loads on first use, kept warm 10 min | preloaded and kept loaded |
| Unprompted speech | off | off | short | short |

Gaming is detected when a running program sits inside a game folder: every Steam library (found from Steam's own libraryfolders.vdf) plus the folders in the config. Entering Gaming unloads the model from VRAM (Ollama `keep_alive: 0`). Closing the game returns to the mode the owner picked.

## Hard rules carried over
- No synthetic input: never move or click the mouse, never type, never steal focus.
- Local first: no cloud model or API call unless the owner opts in. The config refuses a non-local model address.
- No downloading models or changing the production model without the owner's approval (qwen3:8b stays).
- Protected paths and processes, a yes before deleting, an audit log, honest results only.
- Live Windows tests are NOT RUN until run on the owner's PC.

## Milestones
1. **Tray + push-to-talk + mic + modes** (built 2026-11-25; live checks on the PC NOT RUN yet): press the button, hear a chime, speak, press again or go quiet, and the clip is saved and logged. Gaming mode unloads the model.
2. Speech-to-text (whisper.cpp) and the text reply from qwen3:8b through Ollama. Needs model approval.
3. Voice reply (Kokoro bm_fable). Needs model approval.
4. Windows control tools ported from the Python spec (windows, tabs, apps, processes) with the safety layers.
5. HUD, then the wake word.
