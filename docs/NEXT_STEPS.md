# Next steps

## 2026-11-25: milestone 1 (tray, push-to-talk, microphone, modes)

Verified in a Linux sandbox:
- PASS: `dotnet build` of all three projects, zero warnings (warnings are errors).
- PASS: 38 tests in `tests/Jarvis.Tests`: key names, Raw Input parsing (64- and 32-bit headers),
  push-to-talk toggle/hold/silence/no-speech/max-length/pause, audio level, WAV and chimes, orb icon
  layout, modes, game folder matching and Steam libraries, config parsing and validation, the
  model coordinator, and the Ollama client against a fake server.
- PASS: the Win32 struct sizes match Windows x64 (WNDCLASSEX 80, MSG 48, RAWINPUTDEVICE 16,
  RAWINPUTHEADER 24, NOTIFYICONDATAW 976, WAVEFORMATEX 18, WAVEHDR 48, WAVEINCAPSW 80).

NOT RUN (needs Salem's PC):
- The tray orb appears, and its menu opens and works.
- Mouse 5 starts and stops listening, including while a fullscreen game has focus.
- Chimes play; `data\recordings\last.wav` sounds right; the peak level in the log suits the
  0.02 speech threshold for the Arctis Nova 7 mic (and Voicemod, if it is the default mic).
- Starting a game from Steam switches to Gaming and unloads qwen3:8b (`ollama ps` shows nothing).
- Idle RAM and CPU of JARVIS.exe in Task Manager (target: under 60 MB and about 0% CPU).

Known limits:
- Some anti-cheat games block background input listeners. If Mouse 5 does nothing in one game
  only, that game is the cause; note which one.
- Gaming detection uses install folders, as in the Python version. A game outside Steam libraries
  and the listed folders needs its folder added to `gaming.game_folders`.

## 2026-11-25: first live run on Salem's PC

- PASS (from logs/jarvis-2026-11-25.log): JARVIS.exe started, found 5 microphones and 5 Steam libraries,
  and Mouse 5 started and stopped listening (tap to stop and the 8 s no-speech stop both worked).
- FAIL: every turn recorded a peak level of exactly 0.000. The Windows default microphone was a
  virtual mic sending pure silence (Voicemod or Sonar). The old Python JARVIS used
  "Microphone (Arctis Nova 7)" through MME, the same API V3 uses.
- Fixed: `audio.microphone_name` is now "Arctis Nova 7"; the mic is chosen by name on every turn
  (Windows renumbers devices); each turn logs the mic, buffer count and peak; a silent or dead
  mic is reported in plain words with an error chime; `last.wav` is saved for every turn;
  speech threshold lowered to 0.01 (the old min_rms 250 was about 0.008). NOT RUN on the PC yet.

## Milestone 2 (needs Salem's approval first)

- Speech-to-text with whisper.cpp. Needs a ggml Whisper model download (e.g. `ggml-base.en`,
  about 150 MB, or `small.en`, about 500 MB) and the whisper.cpp runtime.
- Send the text to qwen3:8b through Ollama, with the mode's keep_alive (0 while gaming).
- Show the reply as text in the log/tray until the voice is in (milestone 3: Kokoro bm_fable).
