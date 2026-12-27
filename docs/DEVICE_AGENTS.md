# One JARVIS, several computers

JARVIS on Server 2 is the only brain: models, voice, memory, decisions and logs are there and nowhere else. On each other computer runs a small **agent** that looks at that desktop and acts on it.
Computers are added, renamed and removed while he runs (`data/computers.json`); nothing is rebuilt for a new one.

| Part | Where |
| --- | --- |
| Which computer is meant, power, asking first | `Jarvis.Core/Devices/Computers.cs`, `AgentGuard.cs`; `ServerBrain.Computers.cs` |
| The computers, each with its own windows, undo and layouts | `ComputerHub.cs` (a `Seat` each) |
| The line | `AgentWire.cs`, `AgentRunner.cs` |
| Ubuntu | `jarvis-server agent`: `UbuntuWorker.cs`, `DesktopOrders.cs` (the same code as Server 2's own desktop), the GNOME extension |
| Windows | `src/Jarvis.Agent` |

**Which computer:** the one he names; else the one he named in the last 10 minutes ("open YouTube on Server 1" … "move it to the left"); else the one chosen in the app or by "switch to Server 1".
If that one is off, he says so. An order is never done on another computer instead, and he says which one it was when it isn't the chosen one.

**One machine, one entry:** the name typed at pairing is only a name. A computer that calls from the Tailscale address of a machine in `config/devices.json` *is* that machine: it gets its id (`server1`), and that
machine's names become its aliases ("Main Server", "Server One", "Server 1"). An id it had before keeps working (`was`). `ComputerBook.Identify`.

## The line

The agent calls `/agent/link` on Server 2 through Tailscale and keeps the connection; it opens no port. Both sides sign every message (HMAC, a key per pairing, a fresh number per connection, counted), so
nothing can be changed, repeated or sent back. The live screen is a second connection. A lost line is tried again after 2 seconds, later up to 30. The agent refuses a server address that isn't Tailscale's.
Orders: `/desktop/status`, `state`, `windows`, `do`, `input`, `read`, `capture`, `files`, `folder`, `run`, `power`, `health`, `halt`, and `stream`. An agent reports what it can (`AgentAbility`); anything else is answered "I can't".

## Rules

- Restart, shut down, sleep, every command and removing a computer want his yes first. Commands run as his own account, without sudo.
- **Production** (asked at installing): closing a terminal, editor or Docker tool there is asked first; typing into them is refused; project folders (`.git`, `docker-compose.yml`, `package.json` …) aren't moved, renamed or deleted.
- What he types from the app and what a command says stay out of every log on the other computer. The audit on Server 2 has the order and its computer, not typed text.
- "Stop" ends what's under way on every computer.

## Adding an Ubuntu computer (Server 1)

At its own screen, signed in, in a terminal, without sudo:

```bash
cd "$(mktemp -d)" && curl -fsS http://SERVER2:47830/agent/get/ubuntu | tar xz && bash jarvis-agent/install.sh
```

`jarvis pair-agent` on Server 2 prints that line with the address in it and the code. It checks desktop, display and session first, and touches only this account's own folders: `~/.local/share/jarvis-agent`, the GNOME extension, two user services (the agent, at most 600 MB, and the screen for when no monitor is connected, about 35 MB).
Log out and in once afterwards: GNOME learns of an extension only then. Run the same line again to update; the pairing stays. `bash ~/.local/share/jarvis-agent/install.sh --remove` takes it away.
It works while that person is signed in to the desktop. For it to come back by itself after a restart, that account needs automatic login; otherwise the machine is watched as before until somebody signs in.

## Adding a Windows PC

1. Tailscale on, signed in. In a browser on that PC: `http://SERVER2:47830/agent/get/windows`; unpack the zip.
2. Double-click **Install JARVIS Agent.cmd**. Windows says the publisher is unknown (it isn't signed): More info, Run anyway. It wants an administrator, for the service.
3. Type the name (Main PC) and the code from the app or `jarvis pair-agent`.
4. Say yes to the virtual screen, for using the PC with no monitor connected ("Without a monitor" below).
5. For waking it from off: a network cable, "Wake on LAN" on and "ErP" off in the BIOS, and Server 2 on the same home network. The installer sets Windows' side.

The desktop part starts at sign-in and does windows, mouse, keyboard, screen, sound and files. The service runs before that, as LocalService, and knows only health, restart and shut down.
Windows itself doesn't let it work on the lock screen, the administrator prompt or windows of administrator programs, and JARVIS doesn't try. Logs: `%LOCALAPPDATA%\JARVIS\Agent\agent.log`, `%ProgramData%\JARVIS Agent\service.log`.
Not on Windows: virtual desktops, choosing the sound output, taking things back out of the Recycle Bin. Its cameras are JARVIS Camera's (docs/LINUX_SERVER.md). Its microphone isn't used.

## Without a monitor

**Ubuntu (this server and every Ubuntu agent):** the user service `jarvis-screen` (`virtual-screen.js`) asks GNOME for a virtual 1920x1080 screen when no monitor is connected and drops it 1.5 s after one is. It's GNOME's own feature for remote desktops:
no driver, Wayland stays, nothing opens. Windows and apps stay open; a live picture ends for a moment and goes on by itself. `journalctl --user -u jarvis-screen` says which screen it is.
It needs somebody signed in, with the screen unlocked. After a restart that means automatic login on that account, or a sign-in at a monitor. JARVIS changes neither.
No picture may be asked of GNOME 50 while it has no screen: it crashes, and every open app with it. `GnomeShell.PictureAsync` and the extension both check first.

**Windows:** Windows shows no desktop without a monitor or a driver that says there's one. The installer asks, then adds the open source Virtual Display Driver 26.12.3 (MIT, Microsoft's Indirect Display Driver model, signed by SignPath Foundation; not by Microsoft, so
Windows may ask whether to trust it), checked against a fixed SHA-256, beside the graphics driver. The service `JarvisScreen` (LocalSystem, because only that may make a device; no network, no orders) makes its screen while no monitor is connected.
Any program on that PC can talk to the driver over its own local pipe (more or fewer virtual screens); nothing outside the PC can. Uninstalling the agent takes both away. Logs: `%ProgramData%\JARVIS Agent\screen.log`.

## For the app

The list has only what is registered: this server, paired computers, and watched machines without an agent yet (`paired` false). Show it as it comes and keep no device names or ids in the app; `active` in the answer is the one selected.
`online` with `control` false: the agent is there but can't move windows; `detail` says why.

Signed like every `/phone/…` request, through Tailscale only. `ok` false has the reason in `say`. `confirm` true: nothing was done; show `say`, and after his yes send the same again with `"confirmed": true`.
`computer` is optional everywhere; without it the selected one is meant.

| Request | What |
| --- | --- |
| `GET /phone/computers` | `computers`: `id`, `name`, `aliases`, `was` (earlier ids), `paired`, `platform`, `online`, `control`, `active`, `detail` (why not), `abilities`, `production`, `can_wake`, `screens` (each with `virtual` true when no monitor is connected), `cameras`, `seen`, `agent` |
| `POST /phone/computers` | `what`: `select` `id`; `pair` (gives `code`, `seconds`); `rename` `id` `name`; `remove`, `wake`, `restart`, `shutdown`, `sleep`, `health` with `id` |
| `GET`, `POST /phone/desktop` | windows (with `x`, `y`, `width`, `height`), screens, apps. `what`: `state`, `focus`, `minimize`, `maximize`, `restore`, `fullscreen`, `close`, `place`, `to_screen`, `to_workspace` (with `window`), `open`, `play_pause`, `next`, `previous`, `volume_up`, `volume_down`, `volume`, `mute`, `unmute`, `workspace`, `lock`, `folder`, `open_file`, `run` |
| `POST /phone/screen` | one picture of the screen |
| `POST /phone/touch` | `type`: `move`, `click` (`button`: left, right, double), `scroll`, `text`, `keys`; `x`, `y` 0 to 1; `screen`: its number, -1 the main one, left out: all together |
| Live screen | the live video of the cameras (docs/LINUX_SERVER.md, "A camera live in the app") with `screen:ID` as the camera; `cam:ID:N` is a computer's own camera |
| `POST /phone/ask` | anything in words; goes to the selected computer unless he names another |
| `GET /phone/home` | `rooms`, `devices`: `id`, `name`, `kind`, `room`, `on`, `level`, `color`, `kelvin`, `problem` |
| `POST /phone/home` | `id`, or `room`, or neither for all lights; `what`: `on`, `off`, `level` (`level` 0-100), `brighter`, `dimmer`, `color` (`value` rrggbb), `warmth` (`level` in kelvin), `warmer`, `cooler` |

## The TV

Its own driver (`Jarvis.Core/Tv`; docs/LINUX_SERVER.md, "The TV, and which computer is on it"). "Show the dashboard on the TV" opens it on Server 2 and switches the TV there.

## Lights

The words, rooms, app requests and routines are ready, and **no light is connected**: that needs the brand, because each talks differently. `config/home.json` lists them (`id`, `name`, `kind`, `driver`, `address`, `room`, `enabled`);
a driver is one class (`IHomeDriver`: do, state, find), local only, added to the list in `ServerApp`. Scenes are routines: "when I say movie time, dim the lights to 20 percent and …".
