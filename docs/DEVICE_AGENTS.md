# Device agents: one JARVIS, several computers

JARVIS on home server 2 is the brain. On each computer he controls runs a small **agent** that looks at that desktop and acts on it.
Today there is one, on home server 2 itself (Ubuntu). The Windows PC and home server 1 come later; **neither is built or connected yet**.

| Part | Where | What it does |
| --- | --- | --- |
| The brain | `Jarvis.Core/Server` (`DesktopDialog`, `ComputerOrders`, `ContextResolver`, `LayoutBook`, `ActionMemory`) | what he means, what "it" is, layouts, undo, asking first, checking the result. No Ubuntu or Windows code |
| The link | `IDesktop` and `IFiles` (Core), `DesktopLink` (Server) | carries one order to an agent and its answer back |
| The Ubuntu agent | `jarvis-server desktop`: `DesktopHelper`, `UbuntuAgent`, `ui-reader.js`, the GNOME extension | does it on this desktop |

An agent reports its abilities (`AgentAbility`), and asked for something it can't do, it answers so in words he can say. The brain doesn't
choose by abilities yet: with one agent there's nothing to choose.

## What an agent answers

HTTP with JSON. The Ubuntu agent listens on 127.0.0.1 only and wants the shared key in every request.

| Request | Answer |
| --- | --- |
| `GET /desktop/status` | platform, desktop, session, locked, abilities (`AgentInfo`) |
| `GET /desktop/state` | windows (id, app, title, frame, screen, workspace, focused, minimized…), screens with their work areas, workspaces, volume |
| `POST /desktop/do` | one action: `kind` (`DesktopKind`), `target`, `value`, `window`, `app`. Answers `ok` and `say` |
| `POST /desktop/read` | what a window shows: things with role, name, place, whether they can be pressed |
| `POST /desktop/files` | one file action in the home folder; never a permanent delete |
| `POST /desktop/run` | a command, only after his yes to that exact command |
| `POST /desktop/halt` | the emergency stop: ends everything under way, lets go of the mouse button |

`ok` means the agent did it. Whether it really happened is checked by the brain, with a new `state`.

## Adding the Windows PC

1. An agent in C# in the Windows app, with the same requests: windows and places with `SetWindowPos`, reading and pressing with UI
   Automation, `platform` "windows", `session` "win32".
2. The owner's rule for that PC is **no synthetic input** (AGENTS.md, rule 1), so it doesn't report `input`. Moving windows, and pressing through UI
   Automation, need his yes first: they change what has the focus.
3. The network: Tailscale or the home network only, every request signed as the phone's are, a pairing of its own, off until he turns it on. The
   key file of the Ubuntu agent is for one machine and isn't enough for this.
4. In the brain: one `DesktopLink` per computer, chosen by the name he says ("on my PC"), with an action memory for each.

## Home server 1: prepared, not installed

Production runs there, so it gets the Ubuntu agent in its **limited** form (`desktop.limited`, rules in `AgentLimits.cs`, checked on that machine): windows, media, volume and https pages, and it can play his voice. No commands, files, clicks,
typing, clipboard, screenshots or microphone, and nothing with a terminal, Docker tool, editor or password manager. At most 400 MB and 40 % of one core.
It listens on 127.0.0.1 there. JARVIS comes in over Tailscale by SSH, with a key that can only reach those two ports; no port is opened, and Docker, the websites and sshd's settings aren't touched.
`scripts/linux/agent/package.sh` makes the package on server 2; `install.sh` in it is run on server 1 by the owner, tells what it does, wants "install" typed, and `--remove` undoes it.
Still to build once he agrees: the tunnel and a second `DesktopLink` on server 2, chosen by `TvTalk.Settings.Active`, with an action memory of its own so "undo" never crosses machines. NOT RUN: any of it on server 1.

The TV has its own driver (`Jarvis.Core/Tv`, `TvLink.cs`; docs/LINUX_SERVER.md, "The TV, and which computer is on it").

## Lights, speakers

Prepared, nothing connected: `HomeDevices.cs` reads `config/home.json` (a list of `id`, `name`, `kind`: light, tv, speaker, climate or plug, `driver`, `address`, `room`, `enabled`) and hands "turn off the living room lights" or "dim the lights to 30"
to an `IHomeDriver`, one class per brand or protocol. There is no driver yet, so he says that nothing is connected. A driver answers with what the device reported.
