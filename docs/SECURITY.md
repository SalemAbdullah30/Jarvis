# The server's security

Two layers: JARVIS's own door takes only his Tailscale devices (`HomeNetwork.MayEnter`), and the firewall lets nobody else get that far.

    sudo ~/jarvis/harden            do it, or again after a change here     --block NAME: that Tailscale device can't connect to this server any more
    sudo ~/jarvis/harden --check    what's in force, and what works
    sudo ~/jarvis/harden --watch    only the security watch: install it again and see that it runs
    sudo ~/jarvis/harden --undo     everything it set as it was before the first time

It makes copies in `/var/backups/jarvis-harden`, starts a way back that runs by itself after 10 minutes, and takes that off only when a new SSH connection with a key has come in through Tailscale from another device.
New means signed in after SSH was changed. A new window in Blink isn't: it goes into the connection that's already there (`ssh -o ControlMaster=no NAME` at the blink> prompt makes one of its own). The waiting runs as `jarvis-harden-confirm`, so every window may be closed meanwhile.
After each step everything that worked before is checked again; the first thing that doesn't answer brings the old state back: firewall, SSH, containers, the watch, kernel, log and update settings, and the lxd group. Until one run has succeeded, that's the state before the very first attempt.

| What | How |
| --- | --- |
| Home network | nothing gets in, except Tailscale's own encrypted UDP 41641 and answers to a device search (UDP 47840-47847, only open during one) |
| Tailscale | its own rule lets in everything from his tailnet before ufw is asked, so ufw doesn't separate his devices from each other: Tailscale's access rules do, and `--block` |
| SSH | Tailscale only, keys only, never root |
| Containers | published on 127.0.0.1; `jarvis-edge.service` also drops everything from outside before Docker's rules, which come before ufw's. n8n's own guard (`n8n/guard.nft`) keeps the containers from this server, the home network and Tailscale |
| Ollama, whisper, n8n, desktop helper | 127.0.0.1 |
| The door, 47830 | pairing code (6 digits, 3 minutes, 5 tries), then every request signed and good once; 48 connections for each device, 15 seconds to say what it wants. `/`, `/status` and the agents' packages need no pairing |
| Updates | Ubuntu's security updates by themselves, never a restart |

## The security watch

`jarvis-guard.timer` runs `scripts/linux/guard/watch.py` once a minute. It only reads, and writes what changed to `/var/lib/jarvis-guard/events.jsonl`; JARVIS makes notifications of it (`SecurityEvents.cs`).
Told on the phone: SSH from a new address or with a password, failed sign-ins, wrong sudo passwords, new accounts or administrators, changed keys, SSH, sudo or PAM files, a new listening program, port scans, a system account running something from a temporary folder,
the firewall off, Funnel on, wrong signatures at the door, and the watch itself standing still. Only written down: changed services, timers and commands.
It's installed last, after the firewall and SSH are confirmed, and nothing depends on it: when it doesn't run, that's said, with the reason, and the rest stays in force.
There's no fail2ban: SSH takes no passwords and only answers Tailscale, and a ban could only ever hit one of his own devices.
