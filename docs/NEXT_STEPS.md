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

- PASS (Salem, 2026-11-25 03:29): after the fix, the chimes play and last.wav has his voice clearly.

## 2026-11-25: milestone 2 (speech-to-text and the model's reply)

Approved by Salem ("do the next step"). small.en chosen because the Python JARVIS used it.

Built:
- whisper.cpp b5454 CPU build in `tools/whisper` (not in Git). `whisper-bin-x64.zip` SHA-256
  6ba69e34...816ccb matched GitHub's published digest before it was unpacked.
- `scripts/setup-speech.ps1` downloads `ggml-small.en.bin` from Hugging Face and keeps it only if
  its SHA-256 matches Hugging Face's own LFS listing. Salem runs it once (the sandbox can't reach
  Hugging Face).
- `WhisperSidecar`: starts whisper-server hidden on 127.0.0.1:8178 on first use, in a kill-on-close
  job object; stopped right after each reply in Gaming/Standby, after 10 idle minutes in Normal,
  kept loaded in Maximum AI.
- `OllamaChat` + `Conversation`: persona from `config/persona.md`, the real PC time in every
  prompt, the last 6 turns for follow-ups, forgotten after 5 quiet minutes. The mode's keep_alive
  is sent (0 while gaming). Replies are cleaned of markdown for speaking later.
- The reply shows as a no-sound tray notification and in the log, with timings.

Verified in the sandbox: build with zero warnings; 52 tests PASS (new: transcript cleaning, the
whisper client against a fake server, sidecar policy, the chat payload and reply parsing,
conversation memory and forgetting, persona limits, path resolution, config validation);
JOBOBJECT_EXTENDED_LIMIT_INFORMATION is 144 bytes as on Windows x64.

NOT RUN (needs the PC): the model download, whisper-server starting, real transcription quality
and speed on the i7-13700K, the reply from qwen3:8b, the notification, Gaming unloading both.

- PASS (log, 03:40-03:41): "What time is it?" heard correctly four times; the reply gave the real
  time. First turn 11.4 s (speech server start 0.5 s, model load ~7.5 s); later turns about 1.3 s
  (speech-to-text ~1.05 s, model ~0.2 s).
- FAIL: Salem saw no reply. The tray notification never appeared (cause unknown: possibly Focus
  Assist at night, or NIIF_RESPECT_QUIET_TIME). Notification now sent without that flag, and a
  refused notification is logged.

## 2026-11-25: milestone 3 (spoken replies), brought forward

Piper, the engine the Python JARVIS used, so his existing voices work:
- `tools/piper`: Piper 2023.11.14-2 Windows build from GitHub (no published digest for that
  release; SHA-256 f3c58906...1efcea recorded in tools/piper/SOURCE.txt and checked by the script).
- `scripts/setup-voice.ps1` copies the old JARVIS voices from %LOCALAPPDATA%\SalemJarvis\models\piper
  (read only). If none exist, it downloads Alan (en_GB-alan-medium) with Hugging Face's checksum.
- `PiperVoice` writes the reply to a .wav in a hidden process, then plays it. Talking (Mouse 5)
  cuts JARVIS off. The first existing file in `voice.voices` is used: JARVIS High, then Alan.

NOT RUN: setup-voice.ps1 on the PC, how the voice sounds, its speed.

- PASS (Salem, 03:51): the voice works and he likes it ("a bit faster but I like it").

## 2026-11-25: milestone 4, batch 1 (PC control)

The model leads (understanding-first): qwen3:8b gets 18 tools through Ollama tool calling, plus a
read-only screen summary (monitors, front app, open apps, last app acted on) in every prompt.
A quick action that succeeds is confirmed in the tool's own words without a second model call.
Every tool run is written to logs/actions-*.jsonl.

Tools: list_windows, focus_window (AttachThreadInput, no input sent), move_window (SWP_NOACTIVATE
for normal windows; SetWindowPlacement keeps maximized/minimized), window_action
(minimize/maximize/restore/close via WM_CLOSE), open_app (shell Apps folder: classic and Store
apps), open_website (sites and Google/YouTube/Amazon/GitHub/Maps searches), open_folder (known
folders, drives, Recycle Bin, This PC, Everything fallback), search_files (Everything es.exe),
open_file (scripts and installers refused), system_status, top_processes, kill_process
(protected floor + config/protected_processes.json, services refused), volume (Core Audio),
media (WM_APPCOMMAND), set_timer/list_timers/cancel_timer (data/timers.json, spoken when due,
only when idle), open_admin_terminal (UAC).

Verified in the sandbox: zero warnings; 74 tests PASS (new: name matching incl. "chat GBT",
"explore", "clawed", title words, "it"; monitor numbering and words; move geometry; protected
processes; timers incl. restart; durations; websites; folders; Everything arguments; tool
registry; the agent loop incl. quick confirm, repeat blocking and round limit; Ollama tool-call
parsing). MONITORINFO 40, WINDOWPLACEMENT 44, MEMORYSTATUSEX 64 bytes, as on Windows x64.

NOT RUN on the PC: every tool. Known risks: media keys via WM_APPCOMMAND may not reach every
player; focus may be refused by Windows in some cases (reported honestly); apps running as
administrator can't be moved by a normal-rights JARVIS; file search needs Everything + es.exe.

Not ported yet (batch 2+): browser tabs (needed the old browser extension), File Explorer tabs,
YouTube controls, project tools (code search, git changes, tests), file move/recycle, screen
capture/vision, workspace presets, large files/folder size, installed apps list, network info,
hung-app alerts, arranging two apps side by side, the wake word.

## 2026-11-25 04:06: first live test of PC control: false claims

From the log: only "Open Brave" (open_app, OK) and the first "move it to the other monitor"
(move_window, FAILED honestly) ran tools. Every later turn ran no tool, yet JARVIS said
"Closing Brave", "Brave is now in focus", "Moving File Explorer to the second monitor", and made up
RAM numbers. Cause: history held only his short replies ("Opening Brave."), so qwen3:8b copied
them without calling tools. The move failed because Brave was maximized and SetWindowPlacement
alone kept it maximized on the old monitor. The first open_app took 5 s loading the app list.

Fixed (NOT RUN on the PC yet):
- History keeps each turn's real tool calls and results, so the model sees how actions are done.
- ClaimCheck: a reply that claims an action or quotes PC numbers with no tool call in that turn
  gets one nudge to call the tool; if it claims again, JARVIS says plainly it didn't do it.
- Persona: every PC request needs a tool call in that same turn; no "would you like me to".
- Temperature 0.2 for steadier tool choice.
- Maximized windows: restored on the target monitor without activation, then maximized there.
- App list loaded in the background at start-up.
- Tests: 79 PASS, including every false claim from the log.

## 2026-11-25 04:15: Salem's test after the honesty fix

- PASS (Salem): "everything else is working perfectly fine".
- FAIL: monitor numbers were swapped. V3 counted left to right; the old JARVIS (and Salem) call the
  main display monitor 1.
- Missing: Brave tab control.

## 2026-11-25: monitors and Brave tabs

- Monitors: numbered main display first, then Windows' display order (desktop.monitor_order;
  also windows / left_to_right / right_to_left). "Left"/"right" go by position on the desk.
  The start-up log lists each monitor with its number and \\.\DISPLAYn device.
- Brave tabs: V3 speaks the old JARVIS extension's protocol (WebSocket on 127.0.0.1:47801,
  origin chrome-extension://jocfhmbjaapchhbhagnhaobghipldbjl plus the secret token from
  %LOCALAPPDATA%\SalemJarvis\browser\tokens\brave). The extension source is in browser-extension/
  (copied from the old project, same key, so the same extension id). scripts/setup-browser.ps1
  reuses an existing token and folder, or makes new ones and opens brave://extensions.
- Tools: brave_tabs, brave_switch_tab, brave_close_tab, brave_new_tab, brave_go,
  brave_tab_to_new_window, youtube (play/pause/seek/volume/mute/status; needs the one-time YouTube
  permission from the extension's popup, as before). The current Brave window's tabs are in each prompt.
- Tests: 87 PASS (tab matching incl. positions, ordinals, "next", site and title words, other
  windows; site names; reply parsing; request format; handshake incl. RFC 6455's accept example and
  refusing a wrong origin, wrong token or path; monitor orders). MONITORINFOEX 104 bytes.

NOT RUN on the PC: the extension connecting to V3, every tab tool, the new monitor numbering.

## 2026-11-25 04:25: games, and a HUD Salem can really use

Salem: "launch Call of Duty from Steam" only opened Steam; and the old HUD contradicted what he
wants. His standing HUD wishes: one persistent screen, no tabs, no chat log, the orb dominant,
dark and cinematic, every control and setting reachable.

Games: launch_game reads Steam appmanifest_*.acf (every library) and Epic .item manifests and starts
steam://rungameid/<id> or the Epic launcher URL. Matching handles "from Steam", roman numerals and
number words ("black ops 2" = "Black Ops II"). open_app falls back to games; the persona says never
to just open Steam when a game is named.

HUD (hud/ + JarvisApp.Hud.cs + Hud/HudServer.cs + Hud/HudWindow.cs):
- Served on 127.0.0.1:47820 by JARVIS. API calls need the per-start session key (custom header,
  so other web pages can't call it), Host must be 127.0.0.1, only files in hud/ are served, strict
  Content-Security-Policy, and the page never inserts titles or replies as HTML.
- Opens as a frameless Edge app window with its own profile (data/hud-profile); closes when a game
  starts; polling stops while it's minimized.
- Settings save to config/user-settings.json, layered over jarvis.json (which is never rewritten),
  checked before saving; a model must already be installed in Ollama. Saving restarts JARVIS
  (the new copy waits for the old one). "Start when I sign in" = HKCU Run value SalemJarvisV3.
- Checked in the sandbox with a mock API in Chrome at 1600x920 and 1366x768: layout, listening
  state, settings drawer, key capture (F9), save payload, a tab title containing HTML shown as
  text with no script run, a wrong key refused.
- Tests: 97 PASS (new: game manifests and matching, HUD request parsing, key/host checks, static
  file confinement, HUD files have no innerHTML/eval/external URLs, every capturable key name parses,
  settings layering incl. jarvis.json untouched and preview saving nothing, the Talk button).

NOT RUN on the PC: the HUD window, every HUD control, restart after saving, Start with Windows,
launching a real game.

## 2026-11-25 04:55: batch A of "do everything" (Salem approved all, including Do it for me)

- Screen guide: screen_controls reads an app's buttons/tabs/menu items through Windows UI
  Automation (COM, declared by hand in Guide/Uia.cs); show_me draws a click-through highlight and a
  line from a small bubble ("STEP n", caption, Do it for me / Next / ✕). Neither window takes focus.
  When the highlighted control disappears (Salem clicked it), JARVIS moves to the next step itself;
  at most 8 steps. Do it for me / do_it use the control's own Invoke, Select, Toggle or Expand
  pattern: no mouse, keys or focus. Delete/uninstall/erase/reset buttons are only pointed at.
- Screen reading: look_at_screen takes a GDI screenshot of the front monitor (or an app window),
  encodes a PNG (own encoder, ≤1280 px) and asks the local vision model (model.vision_model,
  qwen3-vl:8b) through Ollama; point_on_screen asks it for a 0-1000 position and shows an
  "approximate" (gold) guide. The vision model must already be installed; JARVIS never downloads it.
- reminder_at ("at 6 pm"), side_by_side (DWM frame-aware halves), read_clipboard, start_preset /
  save_preset / list_presets (config/presets.json), spoken alerts for RAM ≥ 90% (~15 s) and frozen
  apps (IsHungAppWindow), only when idle and never while gaming, with cooldowns.
- Found and fixed: Ollama's default context (~4k tokens) would cut off JARVIS's 31 tools and
  instructions; num_ctx is now 12288 (model.context_tokens).
- Tests: 106 PASS. PAINTSTRUCT 72 and BITMAPINFOHEADER 40 bytes as on Windows x64.

NOT RUN on the PC: all of batch A. Biggest risk: the hand-written UI Automation vtables.

## 2026-11-25: batch B

- Files: move_file, rename_file, recycle_file only propose; the yes is checked in code
  (Answer.YesNo on Salem's next words, within a minute) and anything else drops the request.
  Recycle uses SHFileOperation with FOF_ALLOWUNDO (Recycle Bin, never permanent). Layer 1
  ProtectedPaths refuses drive roots, Windows/Program Files/ProgramData/boot folders, system
  files, JARVIS's own folder and secrets, even with a yes; checked again at execution. No overwrite.
  read_file reads text files up to 300 KB (secrets refused). Every change is in the action log.
- File Explorer tabs through UI Automation: list, switch (SelectionItem), close (the tab's own
  close button), new tab ("Add New Tab"). Explorer's English button names are assumed.
- Projects: git folders on the Desktop, Desktop\Coding, Documents, Documents\GitHub and
  source\repos. project_changes runs read-only git status/log (secret-looking names counted, not
  listed). run_project_tests runs the project's own npm/pytest/dotnet test, no shell, 5-minute cap.
- Tests: 111 PASS. SHFILEOPSTRUCT 56 bytes as on Windows x64.

NOT RUN on the PC: all of batch B.

## 2026-11-25 05:16: guide fix and mini HUD

- Log: UI Automation worked (11 Notepad controls read correctly), but qwen3:8b did not chain
  screen_controls → show_me; it echoed Salem's sentence. Fixed with one `guide(goal)` tool: JARVIS
  reads the controls of the window in front (dialogs included, via the raw foreground window),
  asks the model one narrow JSON question (GuidePlan: which numbered control is next, or done),
  and draws the step. After a click (or Do it for me) it picks the next step itself, up to 8,
  speaking each caption. Apps with no controls fall back to the vision model.
- Mini HUD (Guide/Companion.cs): a 380x84 native GDI panel, bottom-right of the main monitor by
  default, draggable (position kept in data/mini-hud.json), never takes focus. Orb colour and a
  breathing ring for listening/thinking/speaking, the last answer or the current guide step, and
  Talk / Stop / HUD buttons. Hidden in Gaming mode and whenever a window covers a whole monitor
  (games, full-screen video); right-click hides it; tray menu > Mini HUD toggles it.
- Tests: 113 PASS. NOT RUN on the PC.

## 2026-11-25: batch C, the island, browser clicking

- Voice: Kokoro v1.0 int8 (bm_fable, speaker 25) through sherpa-onnx v2.0.3's C API, in-process
  (Speech/KokoroEngine.cs), kept loaded; unloaded in Gaming/Standby after speaking and after
  keep_warm_minutes idle. sherpa 2.x has no espeak: it reads only lexicon words and skips the rest,
  so Core/Speech/KokoroText turns numbers, times, money and symbols into words, spells short unknown
  words (PC, GPU), splits compounds, and logs words it still can't say (add them to
  config/kokoro-words.txt). Lexicons: lexicon-gb-en + US-only extras + kokoro-words.txt.
- Faster replies: SpeechChunks plays the first sentence as soon as it's made; the rest is queued
  gaplessly through waveOut (Speech/WavePlayer.cs), which also gives the voice level for the eyes.
  Piper stays as the fallback (whole reply, same player).
- Wake word: sherpa keyword spotter (gigaspeech 3.3M int8, 1 thread) on its own thread. With it on,
  the mic stays open; buffers go to the spotter and are dropped, keeping only the last 0.5 s as
  pre-roll for a turn. Off while gaming or paused. "Jarvis" is stripped from the start of what was
  heard. Phrases in config/wake-words.txt (BPE pieces made with the model's bpe.model).
- Struct layouts checked against c-api.h with gcc (x86-64): TtsConfig 456, GenerationConfig 104,
  KeywordSpotterConfig 184, OnlineModelConfig 136, KeywordResult 56: C# matches.
- Island (Guide/Island.cs) replaces the corner panel: per-pixel-alpha pill at the top centre of the
  main screen, two dot eyes (idle glances and blinks, bounce with the mic, look side to side while
  thinking, pulse with the voice), widens to show live words (a Whisper pass about once a second
  while talking, mini_hud.live_words) then the reply, shrinks back after ~5 s. Click = talk/stop,
  double-click = HUD, drag to move (data/island.json), right-click hides.
- Browser clicking (extension 1.6.0, protocol 10): "page" action with items / click / scroll, run in
  the page only on sites Salem allowed from the extension popup (this site or every site). Counts
  only what is at least half visible below fixed headers, rows top to bottom then left to right;
  YouTube cards (ads skipped), search results (Google, Bing, DuckDuckGo, Brave Search, generic),
  links, buttons. Clicks with element.click() after a short highlight; if a plain link didn't open
  in 1.2 s the tab loads its address. Tools: page_click, page_items, page_scroll. Tested in headless
  Chrome on a YouTube-like grid (scroll then "second video" picked the right card).
- Tests: 120 PASS. NOT RUN on the PC yet.

## 2026-11-25 06:40: first test of batch C, fixes

- Log: wake word, Kokoro (loads in 1.3 s, then ~230 ms per first sentence) and page_scroll worked.
  "Open the first tab" failed 5 times: qwen3:8b called brave_switch_tab with tab "current", and the
  reply "Ratemyprofessors." was one word Kokoro didn't know, so only the "." made a sound ("emma").
- Fixed: QuickCommands (Core/Tools) matches plain tab / scroll / click / stand-by commands in code and
  runs the tool without the model. Kokoro text splits run-together words into known words and says
  nothing for bare punctuation. Tab replies speak the tab's title. A failed quick action now answers
  with the tool's own reason (the model had invented "Brave is not responding"). Focusing a
  minimized window waits for it to restore and tries twice.
- Conversation mode: "Jarvis" starts it; after each answer JARVIS listens again (no chime) until
  "stand by" / "that's all" / "go to sleep", a game starting, or push-to-talk paused.
- Tests: 122 PASS.

## 2026-11-25 06:50: interrupting him

- In a "Jarvis" conversation he starts listening again as soon as he starts answering. If Salem's
  voice is above twice the speech threshold for 0.3 s while he talks, his voice stops at once and
  what Salem says becomes the next command (wake_word.interrupt; best with a headset). Tapping the
  key or saying "Jarvis" still cuts him off immediately. "Stop" / "never mind" / "quiet" stops him
  and does nothing else, without ending the conversation. Tests: 123 PASS.

## 2026-11-25 07:30: daily-helper upgrades

- Follow-ups (Core/Tools/ResultMemory): the last numbered list (files, Brave tabs, windows, videos /
  results / links on screen, projects, biggest files) is kept 10 minutes; "open the second one",
  "the newest one", "close the third one" turn into the right tool for that kind of list, in code.
- Answer modes (Core/Modes/ReplyModes, data/modes.json): detailed / brief, quiet (done-actions get a
  chime, no speaking up), mute (island only), by voice, tray or HUD. "Explain…", "in detail" get a
  longer answer for that request (3x reply tokens). Calls: Windows' mic consent records
  (HKCU\...\CapabilityAccessManager\ConsentStore\microphone, LastUsedTimeStop = 0) on a call-app list
  (Sonar/Voicemod excluded) make JARVIS quiet and pause the wake word; the conversation ends.
- Several commands in one sentence: if every part is a plain command they run in code in order
  (450 ms apart, stop at the first failure); otherwise the model plans (up to 6 rounds). The island
  shows "✓ 2/3 …" as each step finishes.
- Memory (Core/Chat/LongTermMemory, data/memory.json): remember / recall / forget tools; "my X is Y"
  replaces an older "my X is …"; passwords, keys, card numbers refused; relevant facts (all, while
  there are 8 or fewer) go to the model with each request. HUD list with Forget and Add.
- PC info (Tools/PcInfo): disk_space, biggest_folders (12 s cap, junctions skipped), biggest_files
  (Everything sorted by size), folder_size, installed_apps (Uninstall keys), network_status (adapters,
  Wi-Fi name/signal via netsh, router and 1.1.1.1 ping).
- "Yes, sir?" (wake_word.acknowledge) when "Jarvis" starts a conversation, instead of the chime.
- Game routine (gaming.routine): pause YouTube, set volume, close listed apps politely; per-game rules;
  undone when the game closes (volume back, apps reopened); RAM freed is logged.
- Voice check (HUD > Settings): room noise, a read sentence (level, transcript, suggested threshold
  with one-click apply), JARVIS's voice, "Jarvis" with the voice match score.
- Your voice only (Speech/SpeakerCheck, wespeaker ResNet34 26 MB in models/speaker): step 2 of the
  voice check adds to data/voiceprint.json; after 3 recordings, "Jarvis" (last 1.6 s) and conversation
  turns in other voices are ignored (threshold 0.45). Push-to-talk always counts. Unloaded while gaming.
- Tests: 130 PASS. NOT RUN on the PC.

## 2026-11-25 07:45: "I'll do it" but nothing happens (log review)

- Cause: after the helper upgrades the model saw 64 tool descriptions; with qwen3:8b that crowded
  the context and it answered "I'll minimize the PowerShell window for you" without calling a tool.
  The claim check only knew past tense ("minimized"), so it let promises through.
- Fixes: ToolSelector offers ~15-30 tools per request (everyday window/app tools, the groups the
  words point to, tools used in the last two turns). ClaimCheck treats "I'll / let me / I will + verb"
  as a claim (nudge, then "I didn't actually do that"). The prompt size is logged as a warning above
  90% of num_ctx. Persona: never promise, act or say you can't.
- More plain commands run without the model: minimize / maximize / restore / close / focus <app or
  "it">, move <app> to the Nth monitor, pause / play / resume (YouTube, falling back to other media),
  next / previous song, volume up / down / to N / mute / unmute.
- Speech-to-text was being stopped while Salem was still talking (keep-warm check ran with no
  "last used" time); it's now never stopped while listening, and live words skip a pass once he goes
  quiet (so the final pass doesn't wait) and run at most every 1.1 s.
- Kokoro: up to 8 threads, and the last 60 short sentences are cached ("Minimized Steam.").
  Video titles Kokoro can't read (Arabic, etc.) are spoken as "Opening it."
- "Steve" finds Steam (fuzzy app names). Whisper vocabulary gets PowerShell, minimize, pause, tab.
- Tests: 134 PASS.

## 2026-11-25 07:40: YouTube pause/play failed

- "The browser rejected script execution (Error in invocation of scripting.executeScript…)": the
  youtube tool sent seconds/percent only for seek and set_volume, and the extension passed the
  missing values to executeScript as undefined, which Chrome refuses. The tool now always sends both
  (works with the installed extension as is); extension 1.6.1 also passes null instead of undefined.

## 2026-11-25 08:10: faster commands, clearer island, screenshot and paste

- Finish early (push_to_talk.finish_early): when the live words already make a plain command, were
  heard after Salem's last loud buffer, and he has been quiet 450 ms, JARVIS stops listening and acts
  on them at once (no 1.5 s silence wait, no second Whisper pass). Live words do one extra pass right
  after he goes quiet so this can happen. Not used for conversation turns that need the voice check.
- Island: a small label line (LISTENING · SAY "STAND BY" TO STOP / ON IT / WORKING ON IT / DONE /
  JARVIS / COULDN'T DO THAT / GUIDE) above the text; width fits the text (300–640 px, two lines);
  faster expand. Problems go through Core/Hud/Friendly (no error codes or API names, a hint what to
  do); failed actions are also spoken in that wording. The island is excluded from screenshots and
  recordings (WDA_EXCLUDEFROMCAPTURE).
- Screenshot and paste (JarvisApp.Screenshot.cs, extension 1.7.0 / protocol 11): screenshot of the
  screen in front, a monitor, a window or app, or an area (Windows' snipping overlay; he drags).
  Saved to Pictures\Screenshots\JARVIS and put on the clipboard (bitmap + PNG). Delivered to: any
  site in Brave (an open tab, or a known site opened first) by a paste event carrying the PNG into its
  message box (drop / file input fallback), optionally with a message and Send; a folder (saved
  there); a desktop app (brought forward; Salem presses Ctrl+V, since JARVIS never presses keys).
  Tested in headless Chrome on a ChatGPT-like page: pasted, typed, Send clicked after upload.
- Tests: 136 PASS.

## 2026-11-25 08:30: "show me how" upgrade

- Skipping fixed: a step moved on whenever the target's bounding box shifted 40 px (window moved,
  hover, page scroll) or read as off-screen once. Now the target is followed as it moves (the arrow
  follows), and the guide advances only after two missed checks in a row, never in the first second.
  If the model picks the same control again in the same place, it keeps pointing quietly instead of
  counting a new step. "Show me how / walk me through / guide me…" always starts the guide in code.
- New look: no boxes. The island glides next to the target (above it, or below when there's no room),
  shows "STEP n · TAP ME AND I'LL DO IT" and the step, and its eyes look at the target. A click-through
  per-pixel-alpha layer draws a curved arrow with flowing dashes and an arrowhead from the island to the
  target, plus two soft ripples on the spot. Tap the island = do it; right-click = stop; "do it",
  "next", "stop" by voice. Kept out of screenshots. Without the island, the arrow carries its own caption.
- Everything, not just close/minimize: the planner may answer {"open": "<app, site or ms-settings: page>"}
  to get somewhere first (up to twice per guide), then continues there. On Brave pages, the page's own
  buttons, links, tabs and fields come from the extension (1.8.0, protocol 12) with exact positions
  (render widget rect × innerWidth scale) and are tagged so the arrow follows them as the page scrolls;
  "do it" clicks them in the page. The goal's app (e.g. "…in Brave") is used if it's open.
- Tests: 138 PASS. NOT RUN on the PC.

## 2026-11-25 08:20: guide crash, screenshot save error

- Crash: after "Minimize" was pressed, the next step pointed at the minimized window's button, which
  Windows parks at -32000. The arrow layer tried to allocate a 33000-pixel bitmap, CreateDIBSection
  failed, and clearing a null buffer threw inside a window procedure, which ended the app. Fixed:
  targets off every monitor are ignored, the layer is clamped to the screens, a failed bitmap skips
  the frame, and the overlay and island catch drawing errors (the guide hides instead). A guide whose
  window got minimized or closed now ends with "That's it, done."
- Wrong control: the planner said "Minimize PowerShell" but its number pointed at a "backup" tab. It
  now also writes the control's name; if number and name disagree, the name wins.
- Screenshot: saving to OneDrive\Pictures failed with "Could not find file" (most likely Windows'
  Controlled folder access); the save now falls back to data\screenshots and never fails the
  screenshot (it's on the clipboard either way). "Screenshot of ChatGPT" switches to that Brave tab
  and captures Brave; "paste it in the same chat / there" goes back to that tab. Kokoro learned "ChatGPT".
- Tests: 139 PASS.

## 2026-11-25 08:35: "show me how" pointed at the wrong thing

- "Show me how to minimize PowerShell" went to a Desktop folder: the guide used whatever window was
  in front, and finding "PowerShell" by title could pick an Explorer folder with that word. Now the
  app in the goal is found first (GuideRules.AppPhrase), with "PowerShell / cmd / terminal" meaning the
  Windows Terminal (or console) window, never a folder; that window is brought to the front before the
  first step. Already minimized + "minimize" → says so.
- "Minimize Brave" showed Close: window buttons (minimize / maximize / restore / close) no longer go
  to the model; the window's own title-bar button is picked by name (the top-most if there are
  several). If the model's first pick for such a goal is anything else, it's corrected. A one-click
  goal ends after that click ("That's it."); "close … without saving" continues to the dialog. The
  planner can't "open" something else for a window-button goal.
- Tests: 141 PASS.

## 2026-11-25 — "kuwaitgates.com" and a clearer voice

- **Heard wrong:** speech-to-text kept writing "KuwaitGate.com". Three fixes:
  - `speech.corrections` in config/jarvis.json fixes words it keeps getting wrong (heard → meant). This applies to both the final words and the live words. It starts with the KuwaitGates spellings, and you can add your own.
  - `kuwaitgates.com` is in the vocabulary hint.
  - A site name one or two letters off a site JARVIS knows (a dropped s, a split word) opens the known site.
- **Voice:** Kokoro uses `models\kokoro\model.onnx` (full precision, clearer) when it's there, and falls back to the int8 model otherwise. `setup-kokoro-wake.ps1 -Full` downloads it (about 350 MB, only with Salem's go-ahead).

## 2026-11-25 — Fast when it can be, careful when it needs to be

- **Instant, no model:** these now run straight away:
  - "open Steam", "launch Spotify", "open kuwaitgates.com", "go to X dot com"
  - "search for X (on YouTube)", "search YouTube for X", "open YouTube and search for X"
  - "new tab", "play <game>", "scroll down two times"
  - "make Steam smaller / bigger / normal size / the left half"
  If an instant try fails (not an app, not a site), the model gets a go instead of a failure message. Files, folders, settings and presets still go to the model.
- **Speech-to-text once, not twice:** when the live words already heard everything, they are used as the final words. This saves about a second on every request. Turn it off with `push_to_talk.reuse_live_words`.
- **Model warmed while you talk:** a cold model (unused for 10+ minutes) starts loading the moment JARVIS starts listening. The 5.6 s "Open Brave" was a cold model. Not done while gaming.
- **Three speeds for the model:**
  - Quick: short commands; small reply, 4 rounds.
  - Normal.
  - Deep: why, explain, compare, troubleshoot, "not working", plans, long requests. JARVIS says "One moment, sir.", the island shows "Thinking it through", and qwen3 thinks before acting (up to 10 rounds).
  - Settings: `model.think_when_needed`, `thinking_tokens`, `thinking_line`.
  - The log line shows which speed was used.
- **Fewer wrong actions:**
  - New `resize_window` tool, after "make them smaller" minimized them three times.
  - Persona rule: never swap in a different action.
  - "Pause, minimize, Brave." (odd commas) now works as two steps.
  - "Open a new tab and search for X" opens one tab, not two.

## 2026-11-25 (late) — Screenshot, caption and typing into ChatGPT

What the log showed, and the fix for each:
- **"Paste a screw shot to ChatGPT" (misheard):** the model said "Pasted the screenshot to ChatGPT." with no tool call. The claim check missed past-tense verbs such as pasted, typed, sent, saved, copied and clicked, and missed "I'll paste". It also missed "64%" at the end of a sentence. All fixed, and tested.
- **"Take a screenshot and paste it to ChatGPT with a caption, '…'":** the screenshot ran, the paste and caption didn't. Now it's a quick command: the screenshot, then the paste with the caption typed in the same step. Commas inside quotes no longer split the steps.
- **"Type this into ChatGPT":** JARVIS had no way to type into a page, so he said he couldn't. New `type_in_page` tool: the Brave extension (protocol 13, v1.9.0) inserts the text into the page's message box. It only works on sites allowed in the popup, and never sends unless you say "send it". This is DOM text insertion, not keystrokes.
- **"Type this" after a paste:** goes to the same chat as the last paste.
- **Ollama off:** the quick commands (screenshot, paste, type, open, search) don't need Ollama. Only the questions do, and when it's off he says so.
- **Empty model reply:** retried once.
- **Spoken names:** "ChatGPT", not "Chatgpt".
- **Mishearings:** "screw shot", "screen shot", "chat gbt", "chatgbt", "chat gpt" are corrected.

Setup after updating: run `scripts\setup-browser.ps1`, then reload JARVIS Tab Control in brave://extensions. Typing says so until you do.

## Guide that wouldn't end (OBS "Stop Recording")

What happened: "show me how to stop recording" → "do it for me" pressed Stop Recording. The guide then planned the next step again, picked "Stopping Recording…" and pressed it, then pointed at "Stop Recording" again. "Go back" and "stand by" didn't clear it, and nothing ended it on its own.

What changed:
- **Exit words while a guide is up:** "go back", "back to the top menu", "stop showing me", "stop the guide", "close the guide", "hide that", "thank you". They close the guide and say "Guide closed." No model needed. "Stand by" now clears the guide too.
- **Same control is never pressed twice in one goal:** a control that was pressed (or clicked by Salem) is remembered. If the model picks it again, even with a changed label ("Stopping Recording…"), the goal ends with "Looks like that's done."
- **Idle timeout:** the guide closes after 4 minutes with no step shown.
- **Ways out, for reference:** say "go back" or "stop showing me", say "stop", say "stand by", or right-click the JARVIS island.

Tests: 150 passing on Linux. The App was not compiled here (NuGet is blocked in this sandbox), so run `scripts\build.ps1` on the PC.

## RAM: vision model unloads after each screenshot answer

Task Manager showed about 53% RAM in use. JARVIS-related processes (the chat model, the vision model, whisper and JARVIS itself) were about 21% of that. The vision model stayed loaded for the full keep-warm time (10 minutes) after each screenshot question. It now unloads as soon as its answer is back (keep_alive 0). The chat model's keep-warm is unchanged, so normal questions stay fast. Cost: the first screenshot question after a while takes a few extra seconds to load the vision model.

## Log review (2026-11-25): what was still wrong

- **Guide captions named the wrong control:** "Click Don't save" was shown while pointing at "Start Recording" and "Stop Recording" (OBS). A "Click …" caption now always names the control it points at. Other captions are unchanged.
- **"Show me where is Battlefield 6" got "I didn't follow":** "show me where is …" now starts the guide.
- **Whisper heard ChatGPT as "chirgbt" or "chirgpt":** both are corrected to ChatGPT.
- Already fixed earlier in the log (crash in the guide overlay, YouTube `executeScript` error, screenshot folder): the current build has these.
- Still open: a screenshot always tries Pictures\Screenshots\JARVIS first, which Windows blocks, then saves to data\screenshots. It works, but it logs a warning every time. The "Guide closed." reply to "thank you" is also new; say if you want "thanks" kept out.

## Log review (2026-11-25, 23:34–23:35)

- **"Type Battlefield 6" went into ChatGPT while Steam was in front:** typing with no site named used the last page he pasted into, hours earlier, and switched Brave forward to type there. Typing now works only while Brave is already in front. Otherwise it says which app is in front and types nothing. It never takes focus.
- **"Thank you" closed a guide mid-task (twice):** removed from the guide exit words. "Go back", "stop showing me" and the other exits still work.
- Still open: "Now into Steam search" was sent to the Brave tab switcher. That's a tool-choice mistake by the model, not a code bug, so it isn't fixed here.

## Log review (2026-11-25, 23:38–23:39): named things in desktop apps

Every Steam request missed: "Open Library" (taken as an app name), "In Steam, click Library" (sent to the Brave page clicker), "show me where is Battlefield 6" (described in words, then a made-up control name, then an empty vision reply), "type Battlefield 6" (went to ChatGPT).

What changed:
- **point_at (no model):** "show me where is X", "highlight X", "point at X", "Steam, show me where X is", "where is X in Steam". It reads every control and label in the window (not just the first 80), matches names ignoring ™/® and case, and points the arrow at it. Clicking it ends the guide. If nothing has that name, the step-by-step guide finds the way.
- **click_control (no model):** "In Steam, click Library", "click Library in Steam", "click Library". Pressed through accessibility, so it works even when the window is behind another one. "Open Library" with an app in front now presses Library when no app has that name. Risky names (delete, uninstall) are only pointed at.
- **Typing into desktop apps:** "type Battlefield 6" with Steam in front fills the box the guide points at, or the window's search box, through its accessibility value. No keystrokes, no focus change. A named site ("type hi into ChatGPT") still goes to Brave.
- `do_it` reads the window again when the saved controls are stale. "The model gave an empty reply" is no longer spoken. "Button field" → Battlefield.
- The app now builds in the sandbox too (`dotnet build src/Jarvis.App --configfile <empty NuGet.config> -p:NuGetAudit=false`), so build breaks are caught before a patch goes out.

Not verified on the PC yet: whether Steam reports its game list entries to accessibility. If "show me where is Battlefield 6" falls back to the guide instead of pointing straight at the game, say so and I'll check what Steam exposes.

## Daily helper: briefing, routines, health check, learning, Gmail and Calendar

Ideas taken from OpenJarvis and adapted to a voice-first Windows assistant.

- **Morning briefing.** Once a day, the first time you're at the PC between 6 AM and noon (input in the last minute, never in a game, a call, standby, or while JARVIS is talking). It covers date and time, weather (if a location is set), today's calendar, new email, reminders still to come, anything broken, and how many things JARVIS could learn. "Brief me" or "good morning" any time. Times: `briefing.after` / `briefing.until`.
- **Daily reminders.** "Remind me every weekday at 8 am to stretch", "every night at 10 remind me to lock the door". Each is said once a day. If the PC was off, it's still said within 3 hours, then it waits for the next day.
- **Watches.** "Warn me if Brave goes over 3 GB", "tell me when RAM goes above 85%", "alert me if my C drive gets below 20 GB free". Checked every few seconds and said at most every 15 minutes (disk: every 6 hours), never during games. "What are you watching", "stop watching Brave".
- **Health check.** "Run a check", "are you okay", the tray's "Run health check", or `JARVIS.exe --doctor` (which works even while JARVIS is running). It checks the mic, Whisper, voice, wake word, Ollama, the chat and vision models, the Brave extension, the screenshot and log folders, disk, memory, settings and Google, and gives a fix for each problem. It also runs quietly 25 seconds after every start and speaks only if something is broken. Report: `logs\doctor.txt`.
- **Learning from the logs.** At startup it reads the last 3 days of logs and finds (a) names Whisper keeps getting wrong (e.g. "chirgbt" → ChatGPT) and (b) phrases that needed the slow model and then one tool call (e.g. "open our focus steam" → focus Steam). **Nothing is used until you say yes**: "what have you learned", then "learn them", "learn number 2", or "don't learn them". Turned-down ones are never suggested again. Phrases that close, delete, kill or type are never learned. Stored in `data\learned.json`. "Forget chirgbt" undoes one.
- **Gmail and Calendar (read-only).** Set up once with `docs\GOOGLE_SETUP.md`, then say "connect Google". "What's on my calendar (tomorrow)", "any new emails". It only asks Google for read-only scopes. The sign-in token is encrypted to your Windows account (DPAPI) in `data\google-token.bin`, and both that and `config\google-client.json` are git-ignored.
- **Weather.** Fill in `briefing.latitude` / `briefing.longitude` in `config\jarvis.json` (Open-Meteo: free, no account).

Not tested on the PC yet: the Google sign-in (needs your client file), the briefing at a real morning start, and DPAPI. All the logic around them is unit-tested (163 tests), and the app compiles with warnings as errors.

## Speed (2026-11-26): where the seconds went, and the fixes

Measured from the logs (58 model turns, 81 quick turns, 317 recordings):
- **The model loaded twice.** The warm-up asked Ollama to load qwen3:8b with its default context size; every real request asks for 12,288 tokens, so Ollama threw the warm copy away and loaded it again: 5–7 s on the first request after a pause ("Open YouTube tab" 7.3 s, "Resume YouTube video" 10.3 s). The warm-up now asks for the same size.
- **Everything went cold after 10 minutes.** The model, the speech server and the Kokoro voice all unloaded after 10 idle minutes, so the next request paid for all three. Now: 60 minutes in Normal mode, and all three warm up in parallel at startup and the moment you start talking. Gaming and Standby still unload everything.
- **"Act as soon as you stop" rarely won** (22 of 317 turns). The live transcription ran on a 1-second beat, so after the last word it often hadn't started yet when the 1.5 s silence timer ended the turn. Now it transcribes the moment you go quiet and acts after 0.3 s of quiet when the words are a plain command. The silence timer for everything else is 1.0 s.
- **Plain phrases that went to the model:** "open YouTube tab", "resume YouTube video", "stop the video", "what did you learn from me", "tell me what you learned", "accept". All quick now.
- **The model claimed things it hadn't done:** "I reviewed what I learned" and "I've accepted…" with no tool call. The claim check now catches these.
- **Learning suggested "Steam → SteamVR".** A real name is never "corrected" now.

Expected: plain commands about 0.5–0.8 s from your last word to the action, model questions about 1.5–3 s with a warm model.
Trade-off: the model, the speech server and the voice stay loaded for an hour of normal use (roughly 5–6 GB of VRAM and about 1.5 GB of RAM). Lower `model.keep_warm_minutes` to trade speed for memory.

Next step, needs your OK: speech-to-text on the GPU (a CUDA build of whisper.cpp, a download). It's about 0.1–0.2 s per pass instead of 0.5–1.2 s on the CPU.

## "Thank you" means "that's it" (2026-11-26)

Salem's rule: when JARVIS shows him something and he says "thank you", the guide closes and the island goes back home. Restored (it had been removed after two mid-task closes; Salem wants it). Also: "thanks", "thanks Jarvis", "perfect, thank you", "okay, thanks a lot". When nothing is showing, "thank you" gets an instant "You're welcome." with no model. A sentence that goes on ("thanks, now open Steam") is not caught by this.

## Mini HUD (the island), 2026-11-26

- **Guides show the way out.** The top line says what you asked for and the step ("Stop recording in OBS · step 1"). Chips along the bottom say how to continue: "tap: do it", "next", "thank you". The edge is blue while guiding. When the job's done (or you say "thank you"), it shows a green ✓ Done and glides back home.
- **Heard, then understood.** While you talk, a green line under your words shows what they'll do ("→ Focus Steam") as soon as they make a plain command. After a plain command the edge is green and the label says "Done · instant", with what it heard. When the model has it, the edge is purple ("Thinking").
- **Numbered lists.** Tabs, files, videos and results from any list tool, plus "what have you learned", routines, calendar and new email, show as up to 6 numbered rows for about 45 seconds. "Thank you" closes it, and the next request replaces it.
- **Cards.** The briefing (title, a line of counts, chips for events and reminders), reminders, timers, watch alerts, memory and frozen-app alerts, and the startup heads-up. Amber edge for alerts.
- **Follows your screen.** After 1.5 s on the other monitor, the island moves there, to the same spot you dragged it to (relative to the screen). `mini_hud.follow_active_monitor` turns this off.
- **Never covers your window.** While pointing, it sits outside the window you're working in when there's room on that screen, nearest the target. If the window is maximized, it goes just above or below the target, never on it.

Not seen on the PC yet: the drawing itself (GDI on a layered window). The layout, wording, placement and card logic are unit-tested (169 tests), and the app compiles with warnings as errors.

## Log review (2026-11-26, 00:39–01:26): fixes

- **"paste_screenshot failed: The node already has a parent."** A paste that retried (the page wasn't ready) re-sent the same JSON object. Every request now sends a copy.
- **The HUD's settings file kept the old speed values** (`keep_warm_minutes` 10, `silence_stop_seconds` 1.5) and overrode the speed fix. Updated in `config\user-settings.json` to 60 and 1.0.
- **OBS** is found as "OBS Studio", "ops", "obvious", "ups". "Venomize" → minimize, "base it" → paste it, "your GPT"/"JarvisGBT" → ChatGPT.
- **A named app that's closed** ("in OBS Studio", OBS closed) now says so, instead of using the window in front (it had pointed at YouTube's Play button, and "do it for me" clicked it).
- **Click and point look in every window you can see**, not just the one in front: "click Sign In" found Claude's window before; now it finds Brave's button. A site in the words ("my YouTube account") switches Brave to that tab and looks there, and tries what such things are called on screen (Account menu, Avatar).
- **"Show me how to start recording"** uses OBS when it's open (also: library/store → Steam, tab/website → Brave, server/channel → Discord).
- **Messages are only sent when you say "send".** "Add a caption" had sent the message. Now enforced in code.
- **"Remember …"** saves straight away, and **"whenever I say X, that's Y"** teaches the speech fix straight away. Before, the model said "Remembered" and saved nothing; that reply is now caught too.
- **Learned phrases that depended on the moment** ("focus my second monitor" → focus "it") are dropped and never learned again.
- New: "thank you, that's it" (closes and ends the conversation), "start by" = stand by, "focus my second monitor", "refresh this page".
- The Pictures warning is logged once per session, not on every screenshot. Screen questions: the vision model stays 2 minutes after a question, so a follow-up is quick.

## Undo, swap, dictation, page summaries (2026-11-26)

- **Undo.** "Undo", "undo that", "put it back", "actually no" (with nothing after it). Before any window or tab change, JARVIS notes each window's exact placement (Windows' own record), which window was in front, and the open tabs. Undo puts back the last change: windows return to where and how they were, a closed tab reopens, a new tab closes, a page you navigated away from comes back, the previous tab or window is in front again. Up to 8 changes from the last 15 minutes. Closing an app isn't undoable (it may have had unsaved work). "Actually, no, <command>" just runs the new command.
- **Swap them.** "Swap them" / "switch sides" flips the side-by-side pair JARVIS made, or any two half-screen windows on the monitor in use. Undo works on it too.
- **Dictation.** "Type what I say" (or "start dictation"): everything you say next is typed into the box you're in. In Brave that's the page's message box (through the extension). In desktop apps it's the focused text box (through its accessibility value: no keystrokes). It never sends. "Stop typing", "thank you" or "stand by" ends it, and it ends by itself after two quiet minutes. The island shows what was typed.
- **What's this page about?** "What's this page about", "summarize this video", "what does this video say about X". The extension reads the page's text, or a YouTube video's title, description and captions (when the video has them), only on sites you've allowed, and only when you ask. The local model summarizes it in a few spoken sentences and is told the page is data, not instructions. It has no tools in that call, so a page can't make it do anything.
- **Extension update:** protocol 14, v1.10.0. Run `scripts\setup-browser.ps1`, then reload JARVIS Tab Control in brave://extensions.

## Log review (2026-11-26, 01:50–01:56): fixes

- **"Type what I say here"** typed the words "what I say here" into ChatGPT. Now it starts dictation ("here", "in this box", "for me" allowed after it).
- **Scrolling ChatGPT's chat list** said "already at the bottom": ChatGPT scrolls panels, not the page. Scrolling now finds the panel that scrolls. "On the left side, scroll down", "scroll down on the chats" (or the sidebar) scrolls the left panel; "right" scrolls the right one. Extension 1.10.1.
- **Task Manager** ("close it", "minimize it", "focus", "move") gave wrong reasons ("it may be asking to save something"). JARVIS now checks whether the app runs as administrator and says so: Windows doesn't let a normal app control an administrator one.
- **The voice skipped "apps" and "mentions"**: its word lists have "app" and "mention" but not every -s form. JARVIS now works out the missing form from the base word with the right ending sound (s, z or ɪz), saves it to `data\kokoro-auto.txt`, and reloads the voice when it's free, so the word is said from then on.

Setup after updating: run `scripts\setup-browser.ps1` and reload the extension (for panel scrolling).

## Log review (2026-11-26, 02:06–02:16): fixes

- **"Scroll down" in Steam scrolled Brave** (the page behind it). When a desktop app is in front, JARVIS now scrolls that app through Windows accessibility (its own scroll action: no mouse wheel, no focus change). "Scroll to the top/bottom", "a bit", and "on the left side" work there too. Brave in front still scrolls the page.
- **Wrong game picked by number** ("Black Ops 6" matched "Black Ops II"). Names are now compared with numbers kept: Roman numerals count as digits (II = 2, WWII = WW 2, "World War" = WW), ™ and ® are ignored, and if you say a number the name must contain that number. "Battlefield 6" never matches "Battlefield 2042".
- **"Show me Black Ops 2" in Steam found nothing** because Steam only builds the rows on screen. When the thing isn't visible in a desktop app, JARVIS types it into the app's own search box ("Search by Name"), waits for the list to filter, and points at it.
- **"Now type here, this is a test"** wasn't understood. A leading "now", "okay", "so", "then", "please" is ignored, and "type here, …" types the rest into the box in front.
- **New: clear a box.** "Delete that", "clear it", "erase what you typed", "clear the box" empties the box JARVIS last typed or dictated into (ChatGPT's box in Brave, or a box in an app); otherwise the box with the cursor. Only that box, never files. "Undo" right after typing does the same.
- **New: search inside an app.** "Search for Black Ops in my library", "search for Battlefield in Steam", "in the search bar, search for …" fill the app's search box (no new Brave tab). "Go to search" / "click the search bar" points at it.
- **"Close this Steam store page"** tried to close an app called "this steam store". "Close this page / tab / website / video" now closes the Brave tab in front.
- **Old extension warning.** Brave was still on extension 1.10.0, so the panel scrolling from last round never ran. When Brave connects with an extension older than the one in the folder, the island says so (once per run), and "run a check" lists it with the fix.

Setup after updating: run `scripts\setup-browser.ps1`, then press reload on JARVIS Tab Control in brave://extensions (extension 1.10.2, protocol 15), then restart JARVIS.

## Personality (2026-11-26)

- **He has some character now.** The lines he says without the model ("Done.", "Here it is.", "You're welcome.", "Standing by.", the wake reply, undo, clearing a box) have a set of his own, with dry British wit, and never the same one twice in a row. About half the time he keeps it plain, so it doesn't get old.
- **He notices the moment:** the small hours ("It's 3:42, sir. Shouldn't you be asleep?"), a good morning once a day, a third thank-you in ten minutes, a thank-you for something that didn't work, and the same command three times in a row (but never for scrolling, volume or next song).
- **He reads the room.** If you sound fed up ("still not working", "come on", "that's wrong"), he drops the jokes for five minutes, and the model is told to keep it plain. Failures are never a punchline. No jokes while gaming, muted or in a call. The model is also told: no jokes about money, bank details, health or anything private.
- **Model answers** follow the new persona: the films' JARVIS, dry and loyal, an occasional quip after the answer, never instead of it.
- **"The model gave an empty reply"** used to be silent apart from an error sound. Now he says he didn't follow and asks you to say it another way.
- **Turn it up or down by voice:** "be more sassy" / "sass on", "tone it down" (a little wit), "be serious" / "no jokes" / "strictly business". Kept across restarts (data\modes.json). Default: sassy.

## Conversation, not just commands (2026-11-26, from the 03:41–03:50 log)

- **What went wrong.** "How are you doing?" got "I'm just a program… How can I assist you today?". "What can you do?" and "We have so much work to do" got "Sorry, I didn't actually do that": the check that catches the model claiming an action without doing it read normal conversation as a false claim. "I love heavy" got "Would you like me to open a music player?". About ten replies ended with "Let me know if you need anything else."
- **Conversation now has its own path.** When what you say names nothing on the PC and doesn't start with an action word ("how are you", "I'm tired", "what do you think about…", "tell me a joke", "we have so much work to do"), the model answers with no tools at all: nothing can misfire, the false-claim check doesn't apply, and it's quicker (no screen summary, no tool list). It's a little livelier too (temperature 0.7 instead of 0.2, for chat only).
- **Safety net.** If the model decides it was really a request after all, it answers ACTION and the request goes the normal way, with tools. Anything with an app, site, window, tab, file, RAM, volume, timer, weather and so on, anything starting with a verb ("open", "go", "bring"), and short answers ("yes", "the second one") always go the normal way.
- **He remembers the conversation longer.** Commands are still forgotten after 5 quiet minutes (so an old "it" never leaks into a new command); a conversation is kept for 15.
- **Persona:** talk like the films' JARVIS, react to what you said, have opinions, ask one follow-up when it fits, stay in character ("Running smoothly, sir"), and never end with filler. When you're frustrated: one plain sentence owning it, no jokes, no grovelling.

## Not stuck on Brave (2026-11-26, from the 03:57–03:59 log)

- **"Close this tab" with VS Code in front closed a GitHub tab in Brave.** Twice, the second time even after "in VS Code, close this Welcome tab". Tab commands now go to the app you mean: the one you name ("in VS Code, …"), else the window in front. JARVIS finds that app's tabs and their own close buttons through Windows accessibility and presses them (no keys, no mouse). Works for apps that report their tabs: VS Code, Windows Terminal, File Explorer, Notepad. It also handles a misheard name ("wellcoming" → "Welcome") when only one tab starts that way.
- **Brave only when it's meant:** Brave in front, or you say Brave, browser, website, or a site name (YouTube, ChatGPT, GitHub, Gmail). If the app in front has no tabs, JARVIS says so instead of quietly closing a Brave tab. The log lists the tabs he found ("Tabs in Visual Studio Code: 3 found (*Welcome, …)"), so a miss is easy to see.
- **"Bring it back" did nothing** (the model gave an empty reply). It's now undo, like "reopen it" and "open it again": a closed Brave tab comes back.
- **"Thank you" that you never said**, twice, 1.5 s after he started listening while his own voice was still playing. That's the speech-to-text model's habit of writing "Thank you." for silence or echo. A bare thank-you heard while he's speaking (or within 0.6 s) is now ignored and logged.
- **"Do you want to fight?", "Can you help me with some code?"** went down the command path; questions to him now count as conversation unless they name a PC thing or ask him to do something ("can you close this?").

## Useful in every app, not just Brave (2026-11-26, from the 04:08–04:10 log)

- **"Close this welcome tab" right after "focus VS Code" found no tabs**; a minute later the same check found twelve. Chromium-based apps (VS Code, Discord, Steam) build their accessibility list the first time they're asked, so JARVIS now waits and looks again (twice, 0.7 s apart). VS Code's sidebar buttons (Explorer, Search, Source Control) also count as "tabs"; only tabs with their own close button are used now.
- **"Make a new file in VS Code called main.py" had no tool**, and the model tried typing it into Brave ("I can't see VS Code open in Brave"). New, through each app's own front door (no keys, no mouse):
  - **VS Code** (`vscode`): "make a new file in VS Code called main.py" opens a new main.py editor in the folder VS Code has open. VS Code creates the file when you save, so JARVIS never writes it himself. "Open QuickCommands.cs in VS Code" finds it in the open folder (not in node_modules, bin, obj or .git). "Open the Jarvis project in VS Code" opens the project. Spoken names are fixed: "main.python", "main.pyth", "main.by" → main.py; "app dot javascript" → app.js. Secret files (.env, keys) are refused.
  - **Steam** (`steam`): "open my Steam downloads / library / friends / store / Steam settings". "Show me Black Ops 2 in Steam" now opens that game's own library page from its Steam ID: no scrolling, no searching, and only on a clear name match (2 never opens 6).
  - **Windows Settings** (`windows_settings`): "open bluetooth settings", "sound settings", "display", "wifi", "dark mode" (Colors), "windows update", "default apps", "startup apps", "microphone", and more. "Open settings" alone is still JARVIS's own HUD.
- **Typing into a named app**: "type X in VS Code" now goes to that app, never to Brave. The "not found" message no longer says Brave when you named an app.
- **The model gets the right tools for the app you name**: requests about VS Code, Steam, Settings, or "in <app>, …" now offer that app's tools, plus click, point, search, clear and scroll for any app.

## The app in front is where things happen (2026-11-26, from the 04:23–04:25 log)

- **What went wrong.** With build.ps1 open in VS Code, "Summarize it" read the KuwaitGates login page in Brave, twice. "What do you see on this file?" got an invented answer ("a script file with some code for automation") without reading anything.
- **One rule now:** "this", "it", "here", "this file", "summarize it", "scroll down", "close this tab", "new tab", "search for…", "refresh" mean the app you're looking at, unless you name another one. Brave is just one of the apps.
- **Reading what's in front** (summarize_page, for any app):
  - Brave: the page or video, as before.
  - VS Code: the file in the editor (from the window title and VS Code's open folder), read from disk. Unsaved changes are mentioned. "Summarize build.ps1 in VS Code" opens and reads that file. Code gets "what it does and what stands out".
  - Any other app, including ones you install later: the text Windows accessibility reports for the window (labels, lists, documents, text boxes, never password boxes). If an app shows too little text (a game, a picture), the vision model looks at that window instead.
  - New phrases: "what do you see on this file", "explain this code", "what does this code do", "what's wrong with this code", "is this code okay", "read me this file", "summarize this chat / email / window".
- **No more invented descriptions.** If the model describes a page, file or window ("I see a…", "the page shows…") without reading it, it's told to call the tool, and the persona says so too.
- **Search in the app in front.** "Search for X": in VS Code it searches the open folder's files, opens the best match at its line, and lists the others in the island. In Steam it uses Steam's search box, or Steam's store search. In any app with a search box it uses that box. Only a site, "Google", "the web" or Brave in front means a web search.
- **New tab in the app in front.** Windows Terminal opens a terminal tab. In VS Code he tells you to say "make a new file called…".
- **Refresh** only reloads Brave when Brave is in front (or you say Brave); otherwise he says that app has nothing to refresh.
- **Scrolling:** "On the left side through the gaming tab, scroll down, I want to see more games" now scrolls Steam's left list (the extra words after the command are fine).
- **Safety:** JARVIS won't type into a code editor (setting its text could replace your code).

## The island becomes a notch (2026-11-26, after the Nusa reel)

- **Between monitors** it now moves like a notch: it slides up into the top edge of the screen it's leaving, and drops down from the top edge of the other with a small springy settle. It never travels across the gap.
- **Hover it** while JARVIS is idle and it opens into pages (hover the dots to pick one, or the ‹ › arrows):
  - **Now playing**: whatever is playing on the PC (Spotify, YouTube in Brave, any player), from Windows' own media session: album art, title, artist and album, date and time, a progress bar you can click to seek, previous / play-pause / next, and the speaker: hover it and a volume slider appears; slide it. Buttons go through the media session itself, never keys.
  - **Lyrics**: synced line by line, current line bright, the next two dimmer, the panel tinted in the album's colours.
  - **Today**: the time and date, and today's reminders and the next timer.
  - **Timers**: every running timer.
  - **Shelf**: drop files on the island (your own drag) and they sit there with their size; "Clear all" empties it.
- **While music plays** and you're not hovering, the island is a small pill with the album art, the eyes and moving bars in the album's colour. With lyrics on, the pill shows the line being sung.
- **By voice**: "what song is this" (says it and shows it), "show the lyrics", "turn lyrics on/off", "what's on my shelf", "clear the shelf", "open the notch on timers", "show me today", "make the island smaller" / "normal island". "Move these to Project files" or "send these to ChatGPT" works on the shelf files (the model gets their paths).
- **Lyrics are the one online lookup**: they're off until you turn them on ("turn on lyrics", or the ♪ button). Then the song's title, artist, album and length are sent to lrclib.net (free, no account) for synced lyrics, once per song.
- **Minimal**: "make the island smaller" keeps it as a tiny eyes-only pill when nothing is playing. Saved in data\notch.json.
- **Not done**: a size slider (100–150%). The island's drawing is in fixed pixels, so it needs its own careful round.
- **How Now playing works**: JARVIS reads Windows' media session directly (no new packages). Every interface layout and id was copied from Microsoft's generated bindings (windows-rs), not written from memory, because a wrong one would crash JARVIS. Album art is decoded with GDI+. Nothing is read while gaming.

## Docked to the top edge (2026-11-26 afternoon)

- The island floated 6 px below the top as a rounded pill. Now (the default, `mini_hud.docked`) it hangs from the very top edge of the monitor like a notch: zero gap, a flat top that runs into the screen's edge, rounded bottom corners, and small curved shoulders where it meets the edge. No glowing rim along the top.
- Dragging it slides it along the top edge only (left/right); it never comes off the edge. The left-right spot is remembered per screen.
- Between monitors: it slides up out of the top of one screen and drops down from the top of the other.
- While the guide points at something, it detaches and floats beside the target as a pill, then goes back up.
- Set `"docked": false` under mini_hud in config\jarvis.json for the old floating pill.

## Log review (2026-11-26, 14:37–16:17): fixes

- **"Close everything" closed Ollama**, JARVIS's brain, so the next requests failed ("Ollama isn't running"). Closing Ollama is now skipped unless you name it ("close Ollama").
- **Ollama not running at all** (the startup check failed, and at 16:15 a request failed). JARVIS now starts the installed Ollama app himself when it isn't running (at startup and before he needs to think), shows "Waking up my brain", and waits for it. Nothing is downloaded. Off with `"start_ollama": false` under model in config\jarvis.json.
- **Teach a phrase.** "When I say let's begin, open Brave and Claude" was answered with "Yes, sir." and nothing saved; then "let's begin" said "Opening Brave. Opening Claude." twice without doing it. Now:
  - "When I say X, open A and B", "whenever I say X, …", "remember that X means …" saves X (in data\learned.json) and confirms what it'll do. "I mean Brave and Claude" and "open Brave and Claude" both work (the verb carries over). "Open these two" goes to the model, which knows which two from the conversation.
  - Saying the phrase runs every command instantly, no model. "Forget let's begin" removes it.
- **The chat path can no longer claim to do things.** If a conversational reply says it's opening, closing or doing something, the request goes to the tools instead.
- **"Open Claude" opened claude.ai in Brave** first. A name that's an installed app ("Claude") now opens the app; a web address still opens the site.

## Ideas from other projects, built in (2026-11-26 evening)

From the GitHub search (saved in the Jarvis project as jarvis-github-ideas.md). None of it moves the mouse, types or clicks.

- **Plug-in tools (MCP).** Any MCP server you list in `config\mcp.json` becomes tools JARVIS can use, picked by the words you say (its name, its tool names, and the `words` you give it). Start from `config\mcp.example.json`: it has the official **GitHub** server (Docker, read-only by default) and **fetch** (reads web pages as text, needs uv), both off. Written by hand (JSON lines over stdin/stdout), no NuGet package; servers run hidden in a job object and close with JARVIS.
  - Never offered: tools whose names are about clicking, typing, keys, the mouse or the cursor (Windows-MCP's Click/Type/Shortcut tools, for example). A description that mentions the mouse or keyboard also blocks a tool, unless you add it to `allow`.
  - Tools that change things (create, send, delete, run…) wait for your "yes", decided in code like file moves, unless you mark the server `"trusted": true`. A path to a secret file is never passed on; a system folder is never passed to a tool that changes things.
  - "What plug-ins do you have" lists them. Tokens go in the server's `env` in `config\mcp.json`, which is git-ignored and never logged.
- **Voice detector (Silero VAD).** A turn now ends when you stop talking, not when the room goes quiet: a fan, game sound or typing no longer keeps it listening, and quiet speech still counts. Run `scripts\setup-kokoro-wake.ps1` once to download it (about 2 MB, from sherpa-onnx's releases). Without it, loudness decides as before. If it ever misses three loud turns in a row, it turns itself off. Off with `"vad": false` under audio.
  - Already in JARVIS before this round: the "Jarvis" wake word and "your voice only" (both sherpa-onnx). I listed those in the search results as new; they weren't.
- **Reading any app (Windows OCR).** Windows' own text recognition (built in, nothing to download) reads apps that share nothing with accessibility: Steam's store pages, launchers, games, videos, pictures.
  - "What does this say", "read the screen": the new read_screen tool.
  - "Show me the Library tab" in an app without controls: the text is found and pointed at exactly, before falling back to the vision model's guess.
  - "Summarize this" in such an app reads the window's text instead of guessing.
  - look_at_screen gives the vision model the screen's text too, and when the vision model isn't installed it answers from the text alone.
  - Needs a Windows language with OCR (English has it).
- **Notch Today page.** Your Google Calendar events (time order, ones that are over drop off), daily reminders, the next timer, "✉ 3 unread · newest from …", and the weather under the date (when a place is set under briefing). Refreshed every ten minutes, never while gaming.
- **Focus sessions.** "Focus for 45 minutes", "start a pomodoro" (25 minutes): a "Focus session" timer that counts down on the notch.
- **Memory by meaning (the mem0 idea, small and local).**
  - Past conversations are kept in `data\history.jsonl`: 90 days, 3,000 turns at most, never turns with passwords, keys or card numbers.
  - "What did you tell me about that game yesterday?", "what did we talk about this morning?": the recall_conversation tool. "Forget our conversations" (or today's, or yesterday's) deletes them.
  - With the small embedding model in Ollama, facts and past turns are found by meaning ("where are my games" finds "Steam library is on D:"). To add it: `ollama pull nomic-embed-text` (about 270 MB). JARVIS doesn't download it. Without it, word matching works as before.
- **Not done**: OmniParser (a big PyTorch + GPU model). Windows OCR plus the existing vision model cover the same need without it.

## Everyday tools, from Fenn's list, tier 1 (2026-11-26 evening)

Built from fenn.click's feature list, the ones used every day. None of it presses keys or clicks; the Ctrl+Alt shortcuts are keys you press.

- **Clipboard history.** Everything you copy (text and pictures) is remembered, newest first, in memory only: never written to disk, gone when JARVIS closes. Copies that apps mark private (password managers) are skipped, and so is anything that looks like a password, key or card number. Up to 30 items, 8 pictures.
  - "Show my clipboard" (or Ctrl+Alt+H, or the new Clipboard page on the notch).
  - "Copy the second one back" or "copy the link back" puts it on the clipboard, and you paste with Ctrl+V. On the notch, click a row.
  - "Paste what I copied before that" types it straight into the box you're in.
  - "Clear my clipboard history."
  - A picture goes back as PNG, which browsers, Discord, Office and Paint take; a few old apps only take bitmaps.
- **Copy text off the screen** ("copy the text from the screen", Ctrl+Alt+T). Windows' snip overlay freezes the screen, you drag a box, and its words (from an image, a video, a game) are copied as text. Uses Windows' own OCR.
- **Quick settings, changed for real** (no Settings window):
  - "Dark mode" / "light mode".
  - "Brightness 40", "brighter", "dim the screen", "brightness on monitor 2 to 70". This uses DDC/CI, the monitor's own control; if a monitor refuses, turn DDC/CI on in its menu.
  - "Wi-Fi off/on", "Bluetooth on/off".
  - "Switch to my headset", "use my speakers", "switch my mic to the Arctis", "list my audio devices".
  - Night light isn't in this list; "open night light settings" still opens it.
- **Notes**: Markdown files in Documents\JARVIS Notes.
  - "Note that the lab is due Friday" goes into Notes.md with the time.
  - "Add eggs to my shopping list" goes into Shopping list.md.
  - "What's on my shopping list", "read my notes", "open my notes".
  - A Notes page on the notch (Ctrl+Alt+N); click it to open the file.
  - JARVIS only adds lines, never deletes.
- **Voice memos** ("start a voice memo", "stop the memo", or Ctrl+Alt+R to start and stop).
  - It records on its own mic stream, so you can still talk to JARVIS. The island shows "● Recording memo 0:42".
  - It's saved to JARVIS Notes\Memos as a .wav. Whisper writes the transcript next to it as a .md, cut at pauses so no word is split, and a line with the start of it goes into Notes.
  - It stops by itself after 30 minutes (`memo_max_minutes`).
- **Keep awake** ("keep my PC awake for 2 hours", "keep the screen on", "caffeine mode", "let it sleep", Ctrl+Alt+C). No sleep and no screen-off until the time's up or you say so. The island shows ☕.
- **Stopwatch** ("start a stopwatch", "lap", "stop the stopwatch", "reset the stopwatch"). It's shown on the Timers page and in the island.
- **The island when idle:** a running timer or focus session now shows as a pill with its countdown and a progress line along its bottom edge. In order of priority it shows a memo recording, then lyrics, then a timer, the stopwatch, or ☕.
- **Settings** (under `notes` in config\jarvis.json): `folder`, `clipboard_history`, `shortcuts`, `memo_max_minutes`.

## Everyday tools, from Fenn's list, tier 2 (2026-11-26 evening)

Built, all of it read-only (no clicks, no keys typed, no focus taken):
- Calculator: "what's 15 percent of 80", "12 times 4", "4 squared", "2 to the power of 10", "2 + 2". A small parser; no code runs. Refuses division by zero and anything that isn't arithmetic.
- Colour under the mouse: "what's the colour under my cursor" reads the one pixel under the pointer at that moment, copies its hex code, and says a plain name ("dark green").
- Colour picker: Ctrl+Alt+P or "pick a colour". A magnifier (13 by 13 pixels, each shown as a square) follows the mouse over a frozen picture of that monitor. Click picks the exact pixel under the pointer, copies the hex code and shows RGB, HSL and a name. Right-click cancels; it closes itself after a minute. The window never takes focus and sends no clicks or keys.
- Accent colour: "what's my accent colour" reads the Windows accent (DWM ColorizationColor). Windows takes that colour from the wallpaper when it's set to pick from the background. JARVIS does not decode the wallpaper image itself (no new library).
- This month's calendar: "what's on my calendar this month" builds a month grid with a dot on days that have Google Calendar events.
- System status: "how's my PC doing" routes to the existing system_status tool (RAM, CPU, top apps, GPU). The system monitor was already there; this adds the voice shortcut.

Screenshot markup (Ctrl+Alt+M, or "mark up my screen"): a screenshot of the monitor the mouse is on, with Box, Arrow, Undo, Save, Copy and Done buttons. The window never takes focus (it's created not-activating and refuses activation on click), so the app in front keeps the keyboard. Save writes a PNG with the marks baked in; Copy puts it on the clipboard. Right-click or Done closes it.

Quick launch: "pin Spotify to my quick launch", "take Brave off my quick launch", "what's in my quick launch", "launch number 2 from my quick launch". Up to 12 pins, saved in the data folder as quick-launch.json. Launching uses the same app finder as "open X".

Unverified on Windows: the colour pixel read (screen DC; check on a multi-monitor setup), the accent value on his machine, the calendar grid's data, the markup window (drawing on a second monitor, that the buttons take clicks without focus moving), and quick launch.

## Everyday tools, from Fenn's list, tier 3 (2026-11-26 evening)

Tier 3 is the rest of Fenn's everyday list that fits JARVIS's rules (no synthetic input, no focus taken). Built:
- Unit conversions, offline: "5 miles in km", "100 f to c", "2 kg to pounds", "5 cups in ml", "30 mph in km/h". Lengths, weights, volumes, speeds, temperatures; mixed kinds are refused. Money is not included, because it needs live rates.
- Colour under the mouse now also gives RGB and HSL (OKLCH is not done). The colour picker (Ctrl+Alt+P) is the click-to-pick version of the same thing.
- Wallpaper: "change my wallpaper" picks a random picture from his Pictures folder (not the last one). Nothing is deleted or moved.
- Draw on the screen: Ctrl+Alt+D, "draw on my screen", or the draw_on_screen tool. It is the markup window with the Pen ready: freehand strokes, Undo takes a whole stroke, Clear empties the page, Save and Copy still work. It is a frozen picture of the monitor taken when it opens, not the live screen (video and games stay still).

Left out on purpose: QR codes (a full encoder, and nothing offline can check a code it makes), font detection (pixel matching against every installed font), phone link (needs a phone app), replacing the taskbar and Start menu (takes over Windows' own shell), file shelf and Lens search (large UI, and Lens needs an uploaded image).

Unverified on Windows: the pen on a second monitor and whether the toolbar buttons take clicks without focus moving, the wallpaper change, the colour read on a multi-monitor setup, the colour picker's magnifier and clicks on a second monitor, and Ctrl+Alt+D itself.

## Updating JARVIS from inside JARVIS (2026-11-26 evening)

No more PowerShell to rebuild and restart. JARVIS checks GitHub every six hours (a fetch only; nothing changes) and says once when there's a new update. "Update yourself", "update me", or the Update JARVIS button in Settings > Updates runs scripts\update.ps1: it waits for JARVIS to close, pulls with fast-forward only, builds Release, and starts JARVIS again. The log is logs\update-<date>.log.

It refuses (and says why) when the copy has edits in files the update would overwrite, or when this copy has commits GitHub doesn't have. The check itself needs GitHub sign-in to work from the app, so it says "couldn't reach GitHub" when it can't.

Unverified on Windows: the fetch from the app (GitHub sign-in through Windows' credential store), the update script (never run yet; its log is the thing to read first), and the restart. Commits made on this PC are not on GitHub until pushed, so the first real update will report that the copy has changes GitHub doesn't.

