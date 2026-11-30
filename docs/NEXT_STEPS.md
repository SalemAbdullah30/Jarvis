# Next steps

## 2026-11-30 (later): Call of Duty stuck at "Connecting to online services" while JARVIS runs

Salem: with JARVIS running, Call of Duty never got past "Connecting to online services"; with JARVIS closed it
connected at once. Ricochet (its kernel anti-cheat) quietly refuses to go online when a program it doesn't trust
reaches into the PC (players report the same with reWASD and Spybot). What JARVIS did to the game:
- Every 5 seconds, even while gaming, the frozen-app alert went through every window, the game's included:
  OpenProcess on its process to read the name, then IsHungAppWindow on its window.
- The game watcher and every window list (the island looks at windows every 1.2 s) opened each program
  (OpenProcess) to read its path, Call of Duty's processes included.
- Raw Input (Mouse 5, with INPUTSINK), global shortcuts and the clipboard listener stayed on during the game.

What changed:
- `ProcessNames`: a program's path comes from Windows' process list (NtQuerySystemInformation,
  SystemProcessIdInformation), with no process opened. Used by the game watcher and every window list.
  `\Device\HarddiskVolumeN\...` paths become drive paths (`DevicePaths`, tested). Startup logs a self-check line:
  `Process names: read from Windows' process list; ...`, or a warning if the lookup misreads JARVIS himself.
- Alerts and watches don't run at all while gaming.
- Hands off (`gaming.hands_off`, on by default; `gaming.hands_off_games` list, plus any game with an
  Easy Anti-Cheat or BattlEye folder): JARVIS lets go of Raw Input (RIDEV_REMOVE), the shortcuts, the clipboard
  listener, the mic and the wake word, hides the island (no window reading), and starts no request, typed or spoken,
  until the game closes. "Play Call of Duty" goes hands off the moment it launches, before the anti-cheat starts
  (3 minutes to see the game, then back to normal if it never started). Log lines: `Hands off: ...` and
  `Hands off over (... closed)`.
- Profiles: only a tile whose name says account/profile/user ("Add Account") marks a profile row; a bare "+" or
  "New" doesn't. With no app named, profiles are looked for in the window in front and launchers only, with a second
  look 1.5 s later. (The first "open the first profile" at 01:38 pressed a chat in Claude's list.)

Verified (Linux sandbox): `dotnet build` 0 warnings, 0 errors. Tests: 258 passed.

NOT RUN (needs the owner's PC):
- Call of Duty with JARVIS running. How to check: `scripts\run.ps1` (or "update yourself"), check the log has the
  `Process names: read from Windows' process list` line, then say "play Call of Duty" (or start it from Steam).
  The log should show `Hands off: Call of Duty ...`, and the game should get past "Connecting to online services".
  After closing the game, `Hands off over` and Mouse 5 works again.
- If it still won't connect with JARVIS hands off, the next suspect is JARVIS's own process being there at all
  (unsigned exe); send the log lines from the launch.

## 2026-11-30: Steam profiles by place and by name; no more websites for names

From the log of 2026-11-30 00:52 (Steam's "Who's playing?" screen):
- "Click / show me the first profile" and "show me the last profile" all landed on "Add Account" (the + tile).
  Two causes: the model dropped "first"/"last" (it passed just "Profile"), and the stand-in word "Account"
  matched "Add Account" loosely.
- "Open Dr. Man profile" opened https://dr.man/ in the browser ("Dr. Man" was read as an address), and
  "open Salem_Dilawan profile" (speech for Salim_Abdullah1) became a Google search. The log even said
  "q=Sir_Dilawan": the owner-name fill rewrote "Salem" inside his own data.

What changed:
- New `Positions` (Jarvis.Core/Screen): "first", "2nd", "last", "second to last", "number 3", "leftmost".
  For profiles and accounts it finds the "Add Account" (+) tile and counts the tiles laid out like it, before it,
  left to right then row by row. The + is never a profile: the last profile is the one just before it.
  Tabs, buttons, links and list items are counted by kind; anything else by the biggest set of same-size tiles.
- `point_at` and `click_control` take a `position`. If the model leaves it out, his own words are read for it
  ("click the first profile" with thing "Profile" → first).
- Quick commands (no model): "show me the first profile on Steam", "click the last account", "open the second
  to last profile", "open Dr. Man profile", "log into Salim_Abdullah1's account". A miss says the names that are
  there ("The profiles there are: …") instead of handing it to the model.
- A misheard profile name: the clearly closest profile is pointed at (not pressed, it signs in) with
  "Did you mean …? Say do it and I'll open it."
- Stand-in names ("Account", "Avatar" for "profile") must match a whole name now, never part of one.
  "The plus" / "add account" points at the + tile.
- Site guard: `open_website` / `brave_new_tab` with a name that isn't a known site or a real address, while a
  desktop app is in front and he said nothing about the web, looks for the name in that app (and presses it)
  instead of opening the browser. "Dr. Man" is no longer an address (a full stop then a space is a name).
- `Owner.Fill` only swaps the placeholder where it stands as a word, never inside a name, file or link.
- Every pick is logged: `Position pick in Steam: first profile → "…"; 6 profiles (…), left to right: …`.

Verified (Linux sandbox):
- `dotnet build`: 0 warnings, 0 errors. Tests: 255 passed (11 new: positions on a Steam-like row, a wrapped grid,
  a small + tile, name labels only; misheard names; quick commands; the site guard's address check; owner fill).

NOT RUN (needs the owner's PC):
- The real Steam "Who's playing?" screen. How Steam's window reports its tiles to Windows is a guess from
  the log (the + shows up as link "Add Account"). How to check: `scripts\run.ps1`, open Steam to the profile
  screen, then say "show me the first profile", "show me the last profile", "open Dr. Man profile",
  "click the first profile". If a pick is wrong, send the `Position pick in Steam:` log lines: they list
  every tile he counted, in order.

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
