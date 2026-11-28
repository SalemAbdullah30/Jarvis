# Security and privacy

JARVIS can act on your PC, so this page says what it does and doesn't do. The rules behind these
statements are in `AGENTS.md`.

## What JARVIS does not do

- **It does not send keyboard or mouse input.** The code does not use SendInput, keybd_event, mouse_event
  or SetCursorPos. Push-to-talk reads input through Raw Input only.
- **It does not delete permanently.** Deletes go to the Recycle Bin, where they can be restored.
- **It does not move, rename or recycle files without your yes.** Those actions wait for you to say yes, for
  at most a minute, before anything changes.
- **It refuses protected locations.** System folders and secret locations (for example credential stores,
  `.env` files and `.ssh`) are on a block list for file actions.
- **It does not download models.** It talks to the Ollama server you run and never pulls a model itself.
- **It does not connect to a cloud model.** The model address must be a loopback address. A non-local
  address is refused at startup.
- **It does not run tools you didn't add.** External tool servers run only if you list them in
  `config\mcp.json`, which is git-ignored because it can hold tokens.

## What JARVIS stores, and where

| Path | What | Committed? |
| --- | --- | --- |
| `data\recordings\last.wav` | audio of your last turn, overwritten each time | no (git-ignored) |
| `logs\` | JARVIS's log and update logs | no (git-ignored) |
| `data\` | history, lessons, learned phrases, reminders, the Google token (encrypted) | no (git-ignored) |
| `config\user-settings.json`, `config\google-client.json` | your settings and Google client file | no (git-ignored) |
| `models\`, `tools\` | downloaded speech models and tools | no (git-ignored) |

## Network

- **Ollama**: `127.0.0.1` by default. Non-local addresses are refused.
- **Release check**: on by default; `updates.check` set to `false` turns it off. About one request every ten minutes to
  `api.github.com`, sent with a User-Agent that contains the JARVIS version. Nothing is downloaded.
- **Google**: only after you say "connect Google". Read-only Gmail and Calendar. The token is encrypted with
  Windows DPAPI for your account.
- **Brave extension**: talks to JARVIS on `127.0.0.1` only, with a secret token created during setup.

## Reporting a security problem

Please report security problems privately, not in a public issue. Use GitHub's private vulnerability
reporting on this repository (the Security tab). Include the JARVIS version (ask JARVIS, or see the
`jarvis_version` tool), what you did and what happened. Describe log lines instead of pasting them if they
contain anything private.
