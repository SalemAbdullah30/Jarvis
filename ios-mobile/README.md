# JARVIS Mobile

JARVIS for the iPhone itself: press the Action Button, say what you want, and he does it on the phone. He opens
apps, writes WhatsApp and text messages ready to send, sets and deletes alarms and timers, reads and changes your
calendar, adds reminders, calls people, and turns the flashlight on.

His brain is Apple's own on-device model (Apple Intelligence), so it's free, private and works offline. Nothing you
say leaves the phone.

**Needs:** an iPhone 15 Pro or newer on iOS 26, with Apple Intelligence turned on. On other iPhones he still knows a
set of phrases (say "help").

> This is a different app from [JARVIS for iPhone](../ios/README.md), which talks to JARVIS on your PC. You can
> have both installed.

## Install (ESign)

1. On the iPhone, download
   **[JARVIS-Mobile.ipa](https://github.com/SalemAbdullah30/Jarvis/releases/download/mobile/JARVIS-Mobile.ipa)**.
2. Open it in ESign, sign it with your certificate, and install it. (Sideloadly and AltStore work too.)
3. Open **JARVIS** (the green phone icon) and tap the ring once. Allow the microphone and speech recognition.
   He asks for calendar, reminders, contacts and alarms the first time you use each one.

## Wake him with a button

- **Action Button** (15 Pro and newer): Settings > Action Button > swipe to **Shortcut** > **JARVIS** >
  **Talk to JARVIS**. Press and hold the button, then talk.
- **Back Tap**: in the Shortcuts app, make a new shortcut with JARVIS's **Talk to JARVIS** action. Then Settings >
  Accessibility > Touch > Back Tap > Double Tap > choose that shortcut.
- **Siri**: "Hey Siri, talk to JARVIS".

He stops listening by himself when you stop talking. You can also type instead.

## What to say

| You say | He does |
|---|---|
| "Open WhatsApp", "switch to Spotify" | Opens the app (switching is just opening the other one) |
| "Message Ahmed on WhatsApp saying I'm on my way" | Opens Ahmed's WhatsApp chat with the message written. You tap Send. |
| "Text Mom saying call me" | Same, in Messages |
| "Write Sara a polite message that I'll be late" | He writes the message himself, then opens it ready to send |
| "Type see you at 5" | Copies it. In any app, tap the text box and Paste. |
| "Set an alarm for 7 AM", "wake me up at 6:30 tomorrow" | A real alarm: rings on the lock screen and through silent mode |
| "Set a timer for 10 minutes" | A timer that rings like an alarm |
| "What alarms do I have?", "delete my 7 AM alarm", "delete all alarms", "stop the alarm" | Lists, deletes or stops them |
| "What's on my calendar tomorrow?" | Reads your events |
| "Add dentist on Friday at 10 for an hour" | Adds the event |
| "Cancel my dentist appointment" | Deletes it |
| "Create a calendar called Gym" | Makes a new calendar |
| "Remind me to call Mom at 5" | Adds a reminder with an alert |
| "Call Mom" | Starts the call (iOS asks you to confirm) |
| "Flashlight on", "brightness 50%" | Done |
| "Run shortcut Good Night" | Runs any of your Shortcuts |
| "Go home", "close Instagram" | Goes to the home screen (see below) |

## What iOS doesn't allow (for any app)

- **Closing other apps.** No app can close another one. "Close Instagram" takes you to the home screen instead.
- **Pressing buttons or typing inside other apps.** That's why messages open ready to send and you tap Send, and
  why "type" puts the words on the clipboard for you to paste.
- **Clock app alarms.** His alarms are his own (they ring just the same). The alarms you made in the Clock app
  can only be changed there, or by a Shortcut ("run shortcut ...").

Shortcuts fill most other gaps: make a shortcut for anything (Wi-Fi, Focus, Low Power Mode, a Clock alarm) and say
"run shortcut" and its name.

## Settings

The gear on the top right: Apple Intelligence status, speak replies on or off, your **country code** (added to
contacts' numbers saved without one, for WhatsApp), and **My apps** for apps he doesn't know yet, one per line as
`Name = link`, like `Canvas = canvas-student://`.

## How it's built

- `Core/`: the command parser, times, app links and phone numbers. Pure Swift, tested with `swift test`.
- `JARVIS/`: the app. Speech recognition on the phone, AlarmKit for alarms, EventKit for calendar and reminders,
  Contacts, App Intents for the Action Button and Siri, and the Foundation Models framework (Apple's on-device
  model) with tools that run the same commands. When a tool ran, JARVIS says what really happened, not what the
  model guessed.
- GitHub builds it on every change (`.github/workflows/ios-mobile.yml`) and puts the unsigned .ipa on the
  [`mobile` pre-release](https://github.com/SalemAbdullah30/Jarvis/releases/tag/mobile).

To build it yourself on a Mac with Xcode 26: `brew install xcodegen`, then `cd ios-mobile && xcodegen generate` and
open `JARVISMobile.xcodeproj`.
