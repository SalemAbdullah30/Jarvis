# Reporting a bug

Thank you for testing JARVIS. This guide says what to send, and what to remove first.

## Before you report

1. Restart JARVIS once. Many problems go away after a restart.
2. Try the same thing again and note whether it happens every time.
3. Check [Troubleshooting in the README](../README.md#troubleshooting).

## What to include

Write these in a short message (plain words are fine):

- **What you said or did**, step by step, and **what JARVIS did** instead.
- **The time** it happened, and whether a game, a call or a video was open.
- **Your PC**: Windows version, RAM, graphics card (or "none"), and whether you installed from source or the portable ZIP.
- **The version**: shown in the release name, or in `VERSION.txt` in the portable folder.
- **Your microphone's name**, if the problem is about hearing you (Windows: Settings > System > Sound > Input).

## Which files to send

| File | Where it is | When to send it |
| --- | --- | --- |
| JARVIS log | `logs\` (the newest file for the day) | Most problems |
| Setup log | `logs\setup-<date>.log` | Setup or install problems |
| Update log | `logs\update-<date>.log` or `logs\update-zip-<date>.log` | Update problems |
| Doctor report | `logs\doctor.txt` (ask JARVIS to "run a check") | Anything that is not working |

## Remove personal information before you send anything

Logs contain what you said, what JARVIS replied, file names, window titles and web addresses. Before you send a file:

- Open it in Notepad and delete lines with personal content: names, addresses, phone numbers, email addresses,
  account names, and anything you'd not want public.
- Do **not** send `config\user-settings.json`, `config\google-client.json`, `config\mcp.json`, any `*token*` file,
  `data\` folder, `models\` folder or recordings (`data\recordings\`). Some of these hold secrets or your voice.
- If you are not sure, describe the problem in words and leave the file out.

## Where to send it

Open an issue on the project's GitHub page, and attach the cleaned files. Use the title format
`[bug] short description`. Say whether it happens every time.

Do **not** post secrets, passwords, tokens or personal recordings in an issue, even by accident. If you did, delete the
issue and tell the owner.
