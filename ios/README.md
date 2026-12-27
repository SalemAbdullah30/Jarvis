# Jarvis for iPhone

A secure client for Jarvis on Server 2: talk or type to him, look through his cameras, see your machines, your day, your automations and what he
remembers. Nothing thinks on the phone; Server 2 does, on your own hardware. (JARVIS that controls the iPhone itself is [JARVIS Mobile](../ios-mobile/README.md).)

**Get it:** [Jarvis.ipa](https://github.com/SalemAbdullah30/Jarvis/releases/download/iphone-2.1/Jarvis.ipa) (2.1.0, iOS 17 and later). It's unsigned: sign and
install it with your own certificate in ESign, Sideloadly, AltStore or Xcode. Version 2.0.0 stays on
[iphone-2](https://github.com/SalemAbdullah30/Jarvis/releases/tag/iphone-2), to go back to, and 0.1.0 on the
[iphone](https://github.com/SalemAbdullah30/Jarvis/releases/tag/iphone) release.

**Connect it:** Tailscale on, on the iPhone. On Server 2 run `jarvis pair`. In the app, the name `jarvis` and the 6-digit code, good once for 3 minutes.
Signed with the same certificate and bundle identifier as 0.1.0, it keeps that pairing.

## Private by design

- Every request is signed (HMAC-SHA256, one-off nonce) with a secret that crosses the network once, at pairing. It's in the iOS Keychain, or, when the signing
  takes that away, in an encrypted file of the app; Settings says which.
- Plain HTTP goes only to the server's short name, the home network, and Tailscale names and addresses, where Tailscale encrypts it. Everything but talking is
  answered through Tailscale only.
- Speech is recognised on the iPhone. Apple's service is used only if you allow it in Settings.
- Pictures are taken when you ask, looked at on Server 2, and saved nowhere.

## What iOS doesn't allow

- Hands-free works while the app is open and on the screen, not in the background.
- Instant alerts from Apple need a signature with Push and a key on Server 2 (docs/ACCOUNTS_AND_ALERTS.md). Without them the app rings reminders and Canvas deadlines by itself, looks for news in the
  background when iOS allows it, and the Jarvis Alerts page stays for urgent server alerts.
- Widgets and Live Activities need a second signed part, so they aren't in this IPA.

## Code

`App` (start, lock, look), `Model` (link, pairing, connection, conversation, microphone, voice), `Views` (one file per screen). What the server answers:
`src/Jarvis.Server/PhoneApi.cs` and `PhoneMore.cs`, read by `Model/Shapes.swift` and `Model/More.swift`. Build it yourself: `brew install xcodegen`, `cd ios && xcodegen generate`, open `JARVIS.xcodeproj`.
GitHub builds and tests it on every change to `ios/` (`.github/workflows/ios.yml`).
