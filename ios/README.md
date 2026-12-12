# JARVIS for iPhone (JARVIS PC)

Talk to JARVIS on your PC from your iPhone, on your home Wi-Fi: hold the ring and talk (or type), and his answer
shows on the phone and is read out. On the home screen it's called **JARVIS PC**. (Want JARVIS to control the
iPhone itself instead? That's [JARVIS Mobile](../ios-mobile/README.md).)

**Get it:** [JARVIS-iPhone.ipa](https://github.com/SalemAbdullah30/Jarvis/releases/download/iphone/JARVIS-iPhone.ipa)
(the "iphone" test release). It's unsigned: sign and install it with your own certificate in ESign, Sideloadly,
AltStore or Xcode.

**Connect it:**

1. On the PC, open JARVIS's window > **Voice & mic** > **iPhone app**, turn on **Phone link**, then **Pair a phone**.
   If Windows asks whether JARVIS may use private networks, allow it.
2. In the app, type the address and the 6-digit code the PC shows. The code works once, for 3 minutes.

**How it stays private:** the phone and PC talk only on your home network (the PC refuses anything else). Your words
are turned into text on the iPhone; only the text goes to the PC. After pairing, every request is signed with a secret
that never crosses the network again, so another device on the Wi-Fi can't pretend to be your phone.

**Build it yourself:** `brew install xcodegen`, then `cd ios && xcodegen generate` and open `JARVIS.xcodeproj` in
Xcode. GitHub builds it on every change to `ios/` (`.github/workflows/ios.yml`).
