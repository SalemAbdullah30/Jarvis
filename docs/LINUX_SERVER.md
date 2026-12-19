# JARVIS on the home server (Linux)

The home server runs JARVIS's **brain, ears and voice around the clock**: the model (qwen3:8b in Ollama),
speech-to-text (whisper.cpp) and the Kokoro "Fable" voice. The JARVIS on your gaming PC keeps doing what only it can
do there: windows, apps, Brave, the HUD.

```
 room mic ─► [ home server: voice detector ─► whisper ─► "said to me?" ─► brain ] ─► room speaker
                         ▲                                                 │
   iPhone app ───────────┘                     things to do on the PC ─────┴──► JARVIS on the PC (signed)
   JARVIS on the PC ──► its model and speech-to-text run here (signed)        Wake-on-LAN ──► PC
```

## Install (one command)

On the server (Ubuntu 24.04 or newer, x86-64), over SSH or at its keyboard:

```bash
curl -fsSL https://raw.githubusercontent.com/SalemAbdullah30/Jarvis/main/scripts/install-linux.sh | sudo bash
```

It takes 5–15 minutes the first time (it builds whisper.cpp for your CPU and downloads about 650 MB of voice and
speech models, each checked against a known SHA-256). Running it again adds only what's missing and updates JARVIS;
`jarvis update` does the same later. It **never downloads an AI model without asking**, and never changes
`/opt/jarvis/config/server.json` once it exists.

What must already be there: Ubuntu with `sudo`, internet, and **Ollama** on `127.0.0.1:11434` with `qwen3:8b` (the
installer offers `ollama pull qwen3:8b` if it's missing). Ollama in Docker works if it's published on 127.0.0.1:11434.

## Then, once

| Step | Command |
| --- | --- |
| See how everything is | `jarvis status` |
| Test the speaker | `jarvis say "Good evening, sir."` |
| Pick the mic and speaker | `arecord -l` and `aplay -l` list them; put e.g. `"microphone": "plughw:1,0"` in `/opt/jarvis/config/server.json`, then `jarvis restart` |
| Link to JARVIS on the PC | On the PC: HUD > Voice & mic > Phone, turn it on, **Pair a phone**. On the server: `jarvis pair-pc 192.168.1.20 123456` (the PC's address and code) |
| "Jarvis, turn on my PC" | Put the PC's wired network card address in `pc.mac` (Windows: `ipconfig /all`, "Physical Address"), and turn Wake-on-LAN on in the PC's BIOS and network card settings |
| Your voice only | `jarvis enroll` (three 6-second recordings). After this, guests and the TV can't give orders |
| The PC uses the server as its brain | Server: `jarvis pair`. PC, in the Jarvis folder: `powershell -ExecutionPolicy Bypass -File scripts\pair-server.ps1 -Server 192.168.1.50 -Code 123456`, then restart JARVIS |
| The iPhone app talks to the server | Server: `jarvis pair`. In the app, enter the server's address and the code |

## Talking to him in the room

There's **no wake word**. He answers:

- anything with "Jarvis" in it, at the start or the end ("turn on my PC, Jarvis");
- requests said to him: "Can you open Steam on my second monitor?", "Turn on my PC.", "Is my PC on?",
  "How's the server doing?", "What time is it?";
- follow-ups while you're talking with him (20 seconds after each answer).

He stays silent for talk between people ("Do you want some tea?", "We had a lovely dinner") and goes quiet again
right after doing something, so your conversation carries on. Things to do on the PC go to the JARVIS there; if the PC
is off he asks "Shall I turn it on?", wakes it, and does it once it's up. "Stand by" or "that's all" ends a
conversation; "stop" stops him talking.

Stricter: `"mode": "name"` (only sentences with "Jarvis"). Muted: `jarvis mute` closes the room mic until
`jarvis unmute`.

## Private by design

- Audio lives in memory for one sentence and is never written to disk. Sentences that weren't for him are dropped
  and their words aren't logged.
- What he did is in `/opt/jarvis/data/audit-YYYY-MM.log` (readable by the jarvis account only).
- The door (port 47830) answers the home network only (and Tailscale, when the installer found it). Every device pairs
  with a 6-digit code that lasts 3 minutes; every request after that is signed, can't be replayed, and a changed body
  fails. Ollama and whisper listen on 127.0.0.1 only; the PC can use them through the door, but never to download,
  create or delete a model.
- `GET /status` (for the TV dashboard) shows health only: CPU, memory, disk, temperatures, whether the PC is on. No
  words heard or said.

## When something doesn't work

| What you see | What to do |
| --- | --- |
| `jarvis status` says JARVIS isn't running | `journalctl -u jarvis -n 50` says why |
| "Room mic: … cannot find card" | Wrong `microphone`: `arecord -l`, then e.g. `plughw:1,0` |
| He hears himself | Use a headset-style mic or move the speaker away; he ignores the mic while he talks |
| "Ollama isn't answering" | `curl 127.0.0.1:11434/api/tags`; start Ollama or publish its Docker port on 127.0.0.1 |
| The PC doesn't wake | Wake-on-LAN off in BIOS or the network card's Power Management, or the PC is on Wi-Fi |
| Pairing refused | Codes last 3 minutes and one device: `jarvis pair` again |

Remove: `sudo systemctl disable --now jarvis && sudo rm -rf /opt/jarvis /etc/systemd/system/jarvis.service /usr/local/bin/jarvis && sudo userdel jarvis`.
