# Changelog

## 3.1.0 (2026-11-30)

- "Play the video X" plays a video or song on the PC; "pause" and "play" reach whatever is playing (Windows Media
  Player, VLC, Spotify), not only YouTube in Brave. Names are never turned into websites he didn't ask for.
- Games with a kernel anti-cheat (Call of Duty and others): JARVIS lets go of everything until the game closes, so the
  game can go online. Program names are read without opening any program.
- "Show me the first profile", "click the last account", "open Dr. Man profile": profiles and other tiles by
  place (left to right, the + tile not counted) or by name, in the app in front. Names said while an app is open
  are never opened as websites.
- A request that's stopped always ends: JARVIS is never left "thinking".

## 3.0.0

First public version of JARVIS V3 (Native Edition).

- Push-to-talk on any key or mouse button (default: Mouse 5), with an optional "Jarvis" wake word.
- Speech-to-text with whisper.cpp, and spoken replies with Kokoro (or Piper) voices.
- Replies from a local model through Ollama. Ollama must be on a loopback address.
- Windows control: windows and monitors, desktop icons (tidy, arrange, undo), apps, games (Steam library),
  Brave tabs, files (moves, renames and recycles wait for a yes; nothing is deleted permanently), screenshots.
- Lessons from correction: JARVIS saves what you taught him after he does the right thing.
- A HUD with settings and modes, and gaming detection that keeps JARVIS quiet while a game runs.
- Release notices from GitHub every ten minutes (`updates.check`; on by default, set it to false to turn it off).
- Optional read-only Gmail and Calendar after you say "connect Google".
