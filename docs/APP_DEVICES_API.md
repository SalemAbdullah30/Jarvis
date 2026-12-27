# What the app's Devices tab still needs from Server 2

For the JARVIS session on Server 2. The iPhone app 2.2.0 (branch `ios-2.2`, `ios/JARVIS/Model/Gadgets.swift`) already asks for everything below and uses it as soon as it's there; no new app is needed.
Until then these two paths answer 404 `{"error": "not found"}`, and the app lists what can't be done as "Not possible yet".

**Used as it is, please keep:** `GET`/`POST /phone/computers` (`select`, `pair`, `rename`, `remove`, `wake`, `restart`, `shutdown`, `sleep`, `health`), `GET`/`POST /phone/desktop`, `/phone/screen`, `/phone/touch`, `/phone/video` with `screen:ID`,
`GET`/`POST /phone/home`, `/phone/cameras`, `/phone/audio` (`outputs`), `/phone/tv` (`sets`, `pair`, `code`, `pair_vizio`, `code_vizio`).

**For all of them:** signed like every `/phone/…` request, Tailscale only, snake_case, times as `yyyy-MM-ddTHH:mm:ss` on the server's clock. `ok` false has the reason in `say`. `confirm` true: nothing was done; the app shows `say` and sends the same again with `"confirmed": true`.
Say "connected" only for what really answered. Tokens and keys stay on Server 2, never in an answer or a log. Changes are kept in `data/`, not in `config/`.

## 1. `GET /phone/integrations`: what can be added

```json
{ "integrations": [ {
  "id": "hue", "name": "Philips Hue", "category": "light", "detail": "Through the Hue Bridge",
  "discover": true, "available": true, "problem": null,
  "steps": ["Plug the bridge into the router"],
  "fields": [ { "key": "address", "label": "Address", "kind": "text", "required": false, "hint": "Empty: it's looked for", "options": null } ]
} ] }
```

- `category`: `light`, `plug`, `hub`, `camera`, `speaker`, `tv`, `ubuntu`, `windows`; any other word is shown under "Something else".
- `available` false with `problem`: listed with that reason and can't be chosen. Only list a brand that has a working driver (`IHomeDriver`).
- `fields.kind`: `text`, `number` or `secret`; with `options` it's a choice.

## 2. `POST /phone/integrations`: finding and adding

| `what` | Also sent | Answer |
| --- | --- | --- |
| `discover` | `id` (optional: one kind) | within 40 s: `ok`, `say`, `found`: `key`, `integration`, `name`, `category`, `detail`, `known` (already added). `IHomeDriver.FindAsync` on the home network. Adds nothing |
| `begin` | `id`, `fields` (object), `found` (a `key`, optional) | `ok`, `say`, `step`, `pairing`, `prompt`, `device` |
| `finish` | `pairing`, `code` (empty for a button) | the same |

`step`: `code` (he types what the device shows; `prompt` says where), `button` (he presses something on it, `prompt` says what, then `finish`), `done` (added; `device` is its id as in 3). `pairing` is a random one-time value, good for about 5 minutes.
Addresses he types or that are found must be on the home network or Tailscale.

## 3. `GET /phone/registry`: his settings for each device

```json
{ "rooms": ["Living room"], "devices": [ {
  "id": "computer:server1", "icon": "server.rack", "room": "Office",
  "permissions": [ { "id": "commands", "name": "Run commands", "detail": "Each one asks first", "allowed": true, "locked": false } ],
  "can": ["rename", "arrange", "remove", "reconnect", "check"]
} ] }
```

- `id` is the app's: `computer:ID`, `home:ID`, `camera:ID`, `tv:android` or `tv:vizio` (the ids in `sets`), `speaker:NAME`. Every registered device is listed, with what can be done to it in `can`.
- `icon`: a word of up to 60 characters from the app (an Apple symbol name), kept and given back unchanged.
- `permissions`: one per ability that may be switched (`AgentAbility` for computers). **Enforced on Server 2** for voice, app, routines and the model alike. `locked` true: shown, can't be changed here (the asking on a production computer, for example).

## 4. `POST /phone/registry`

| `what` | Also sent | Answer |
| --- | --- | --- |
| `rename` | `id`, `name` | `ok`, `say`; the name counts for voice too. Computers use `/phone/computers` as now |
| `arrange` | `id`, `icon`, `room` (empty: none) | `ok`, `say`; the room counts for "the lights in the office" |
| `permission` | `id`, `permission`, `on` | `ok`, `say`; `confirm` when more is allowed on a production computer |
| `remove` | `id` | `confirm` first; then its key is erased here and, where the brand can, there |
| `reconnect` | `id` | tries now; `ok` only when it answered |
| `check` | `id` | `ok`, `checks`: `name`, `ok`, `detail`, each really tried (found on the network, signed in, answers, does what it's told) |

## 5. Small additions to what exists

- **`POST /phone/computers` `pair`:** also `install`, one per system: `{"platform": "ubuntu", "command": "…", "url": "http://…/agent/get/ubuntu", "steps": ["…"], "available": true, "problem": null}`. `platform` is `ubuntu` or `windows`; `available` false when the package isn't in `/opt/jarvis/agents`.
  Without it the app builds the address from `addresses` and `port` and shows the steps of docs/DEVICE_AGENTS.md, and can't tell that a package is missing.
- **`GET /phone/home`:** devices added while he runs (now only `config/home.json`, read at the start, with no driver in the list). `kind` also `plug` and `hub`; for a plug `on`, and `watts` if it measures.
- **`GET /phone/cameras`, `/phone/audio`:** network cameras and Wi-Fi speakers in the same lists once there's an integration for them; the live picture through `/phone/video` with the same id.
- **`/phone/tv`:** `forget` with `value` `android` or `vizio`, to remove a TV; `remove` in the registry can use the same.

## First choice of drivers

Nothing for lights, plugs or hubs exists yet. The brands in the house decide; local ones only (docs/DEVICE_AGENTS.md, "Lights"), no cloud account and no paid service.
