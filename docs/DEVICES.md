# Adding devices from the app

Everything is added in the app under Devices, Add: no terminal on Server 2 is needed. The app's requests are in `docs/APP_DEVICES_API.md` (it comes with the app's branch). Computers: `docs/DEVICE_AGENTS.md`.
Finding shows what's there and adds nothing. Adding needs his choice, and mostly a code or a button on the device itself.

## What there's a driver for

| In the app | Added by | What works | Met a real one |
| --- | --- | --- | --- |
| Android TV, VIZIO | code on the TV | as before (`TvTalk`); one of each kind | Android yes, VIZIO no |
| Ubuntu computer | command and code | `docs/DEVICE_AGENTS.md` | yes |
| Windows computer | installer and code | the same | no |
| Philips Hue (bridge) | button on the bridge | lights: on, brightness, colour, warmth; plugs | no |
| Shelly, old and new | address or search, its password if set | relays, plugs with watts, dimmers | no |
| TP-Link Kasa | address or search | plugs, power strips, dimmers, lamps, watts. Newer firmware and Tapo want TP-Link's account: not possible | no |
| WiZ, LIFX, WLED | address or search | lights | no |
| Home Assistant | address and access token | its lights, switches, speakers and cameras, and so Matter, Zigbee, Z-Wave and Thread. Locks, doors, garage and alarms are left out on purpose | no |
| MQTT with Zigbee2MQTT | broker's address, name, password | Zigbee lights and plugs | no |
| Google Cast | address or search | volume, mute, pause, play, next | reading, on the TV; no speaker |
| Sonos | address or search | the same | no |
| Network camera | ONVIF, or its picture address | pictures, and live as one picture after the other | no |

**Not there:** pairing a Matter device without Home Assistant (its own certificates and Bluetooth or Thread radio); a camera's H.264 stream (RTSP), for smooth live video; JARVIS's voice out of Wi-Fi speakers; other TV brands; locks and alarms.

## By voice

A device is understood by its name as soon as it's added: "turn on the coffee maker", "dim the desk lamp to 30 percent", "make the ceiling blue", "pause the kitchen speaker", "set the volume of the kitchen speaker to 20",
"turn off everything in the office", "what's in the kitchen", "is the coffee maker on", "show me the front door camera", "who's at the front door". In other words the model does it with its `house` tool, which knows the registered names and nothing else.
What he hears is what the device says about itself afterwards, not that something was sent.

## Where things are

- `Jarvis.Core/Home`: `Brand` (one class for each), `HomeScan` (mDNS, SSDP, UDP), `HomeSetup` (find, add, check, remove), `HomeTalk` (words), `HomeHttp`, `HomeCameras`. `Jarvis.Server/HouseBrands.cs`: TVs and computers in the same list. `PhoneRegistry.cs`: the app's requests.
- `data/home.json`: the devices. `data/home-keys.json`: their keys, readable by the service only. `data/registry.json`: icons, rooms, names and what he turned off.
- **A new brand:** a class like `WledBrand` and one line in `ServerApp`. The app, voice, rooms, permissions and checks need nothing.

## Rules

- Requests come from a paired phone through Tailscale. Searching stays on the home network's own card (not Docker, not a VPN), and asks Tailscale on this machine for his own computers that are on.
- An address must be at home or on Tailscale; the internet, this machine itself and names are refused, on every connection. The certificate a device showed when it was added is the only one that gets its key later (Cast has none that lasts, and gets no key).
- Permissions are looked at where an order goes through: `ComputerHub` and `DesktopLink`, `HomeDevices`, `CameraBook`, `TvTalk`. So they hold for voice, app, routines and the model. The emergency stop has no switch. Allowing more on a production computer asks first.
- Removing asks first, erases the key here, and at a Hue Bridge if it lets us.
- One that doesn't answer is looked for again by its serial number, at most every ten minutes: another address from the router isn't a new device.
- What he adds to a hub later comes with "Reconnect" on the hub, not by itself.

## Updating agents

"Update the agent on Main Server", or `POST /phone/computers` with `what: update` (asks first). The agent fetches the package from Server 2 itself, installs it only if its SHA-256 is the one in the signed order, and is done when it has called back with the new version.
Needs agent 3.7.0 there; an older one has to run the install command once more. On Windows the installer needs an administrator's yes, so it's run there. `update` in `GET /phone/computers` is the newer version, or null.
