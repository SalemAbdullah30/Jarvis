# Next steps

## 2026-11-29: Graphite & Ice redesign

What changed:
- The island: a ring core replaces the eyes (breathes when ready, fills with the mic level when listening,
  an orbiting violet arc while working, a waveform while speaking, a check when done, a warning on a problem).
  New palette, a quiet graphite edge while idle, cards with the core on the left and the words beside it.
- The idle pill shows Bluetooth (first device, or on/off) and the network (Wi-Fi name or "Ethernet").
- The opened notch: icon tabs in their own row instead of dots, no hover-switching, no hidden arrows.
  New Connections page: network and Bluetooth tiles, a working Bluetooth switch, a row per connected device.
- On the bottom screen edge the notch rises from that edge instead of keeping the top shape.
- Connections are read without PowerShell: adapters from .NET (wired PCs show "Ethernet"), connected
  Bluetooth devices from SetupAPI, radios from Windows' radio list. Failures and changes are logged
  as `Connections:` lines; nothing fails silently any more.
- The HUD: a sidebar app (Home, Voice & mic, Brain, Answers, Memory, Shortcuts & phrases, Desktop & games,
  Updates, About & logs). Home has the core, status chips, Type to JARVIS, and cards for the PC,
  connections (with the Bluetooth switch), mode, windows, last turn, timers, Brave tabs, sound and launch.
  A save bar appears only when a setting changed. New endpoints: `links` in `/api/state`, `POST /api/bluetooth`.

Verified (Linux sandbox):
- `dotnet build`: 0 warnings, 0 errors. Tests: 244 passed.
- The HUD pages rendered in headless Chrome against a stand-in API with sample data: Home, Voice & mic,
  Brain, Shortcuts & phrases, Desktop & games. Every element the script looks up exists; no duplicate ids.

NOT RUN (needs the owner's PC):
- The island's new drawing (ring core, pill, notch tabs, Connections page, bottom-edge shape).
- The Connections reading on real hardware (Ethernet, the Arctis Nova 7, the Bluetooth switch).
- The HUD against the real JARVIS API.
- How to check: say "update yourself" (or `scripts\run.ps1`), leave him idle for a few seconds, click him,
  open the Connections tab, then open the HUD (double-click him). Send the `Connections:` log lines if
  anything reads wrong.

Not done yet:
- A vertical pill for the left and right edges (he sits there with the normal rounded shape).
