# Real WhatsApp Engine

The Go engine (`whatsapp-engine/`) runs in one of two modes, chosen by
`ENGINE_MODE`:

| Mode | What it is | Used by |
| --- | --- | --- |
| `real` (default) | `RealManager`, backed by `go.mau.fi/whatsmeow` (version pinned in `go.mod`). Talks to WhatsApp for real. | docker-compose, production |
| `simulated` | The in-memory `Manager` fake, plus the `/simulate-scan` and `/simulate-incoming-message` routes. Never dials WhatsApp. | `EngineIntegrationTests` (wire-contract tests) |

The simulate routes exist only in simulated mode; a real-mode engine returns
404 for them.

## Sessions and persistence

Each gateway instance gets its own whatsmeow device store at
`WHATSAPP_SESSION_DIR/<instance-id>.db` (SQLite via the pure-Go
`modernc.org/sqlite` driver, so there is no CGO). docker-compose mounts the
`whatsapp-sessions` volume at `/data/sessions`. These files hold the linked
device's keys, so treat them as secrets.

- **Startup restore.** On boot, `RestoreSessions` loads every session file and
  reconnects the paired ones automatically. You do not need to call
  `/connect` again after an engine restart. Unpaired leftovers are loaded but
  not connected.
- **Logout** (API logout, or "Log out" on the phone's Linked devices screen)
  unlinks the device when WhatsApp is reachable, then always deletes the local
  session files and attaches a brand-new, unpaired whatsmeow client. A later
  `/connect` therefore starts a clean QR pairing. It never reuses a client
  that was already logged out.

## Pairing (QR)

`connect` opens whatsmeow's QR channel and the websocket. QR codes then arrive
asynchronously and rotate: about 60 s for the first, 20 s for each later one.
`GET /api/v1/instances/{id}/qr` returns the current code plus `qrImage`, a
`data:image/png;base64,...` rendering you can open directly in a browser.
Until a code exists, or once the instance is paired, the endpoint returns 409
`QR_NOT_AVAILABLE` and leaves the instance's status alone. If no code is
scanned before they run out, the instance goes to `Disconnected`; call
`connect` again. QR codes are never logged.

`scripts/pair-whatsapp.ps1` automates connect, QR display and status polling.

## Status

The engine tracks whatsmeow events: `Connecting`, `QrRequired`, `Connected`,
`Disconnected` (whatsmeow reconnects by itself after network drops),
`LoggedOut`, and `Error` (connect failure, temporary ban, outdated client).
The API syncs its stored status from the engine on
`GET /api/v1/instances/{id}/status`. Sending requires the stored status to be
`Connected`, so read the status once after pairing.

## Sending

- Recipients may be digits only (`923001234567`, which the public API
  requires), `+923001234567`, or a full JID (`...@s.whatsapp.net`, `...@g.us`).
- Media is downloaded by the engine and uploaded to WhatsApp. The kind is
  chosen from the MIME type (explicit `mimeType`, then the origin's
  `Content-Type`, then content sniffing): `image/*` becomes an image,
  `video/*` a video, `audio/*` audio, anything else a document. The
  `/messages/document` endpoint always sends a document. `fileName` and
  `mimeType` are persisted with the message, so retries resend them.
- Media fetches allow HTTP(S) only, are capped at 50 MiB, and refuse
  non-public addresses. That check runs at dial time, on the exact IP being
  connected to, for every redirect hop, so DNS rebinding cannot bypass it.
- Error mapping: bad recipient, bad instance id, or rejected media gives 400
  (the gateway marks the message Failed). Not connected gives 409. Anything
  else gives 500, which the gateway treats as transient and retries with
  backoff. The engine adds no retry layer of its own.

## Receiving

Inbound user messages (text, image, video, document, audio, sticker) become
`message.received` events on `GET /internal/events`. They carry `messageId`,
`fromJid` (the reply target: the sender for DMs, the group for groups),
`senderJid`, `chatJid`, `isGroup`, `pushName`, `text` and `type`. Your own
messages, status updates, reactions and protocol messages are skipped. Where
WhatsApp addresses a sender by LID, the phone-number JID is used when known.
The queue is in memory and bounded (10,000 events); the API's
`EngineEventPollingWorker` drains it every few seconds and persists
idempotently by `messageId`.

## Tests

- Go (`cd whatsapp-engine && go test ./...`): `RealManager` logic against a
  fake whatsmeow client (QR flow and rotation, QR timeout, status
  transitions, auto-reconnect, logout with a fresh re-pair, remote logout,
  startup restore, instance isolation, JID mapping, media kind and MIME, event
  conversion and filtering, queue bounds), the dial-time SSRF guard including
  redirects, the real SQLite session store, and the router.
- .NET: `EngineIntegrationTests` runs the real engine image in
  `ENGINE_MODE=simulated`, so it is deterministic and never touches WhatsApp.
- Only a real phone can verify actual pairing, delivery and inbound messages.
  See [real-whatsapp-test-plan.md](real-whatsapp-test-plan.md).
## Linked device name and logs

`WHATSAPP_DEVICE_NAME` (default `WhatsApp Gateway`) is the label shown on the
phone under Linked devices, and the platform is reported as desktop. Both are
sent only at pairing, so an already linked device must log out and pair again
to pick them up.

Set `ENGINE_LOG_FILE` to keep engine logs after the terminal closes
(`scripts/start-local.ps1` uses `.run\engine.log`). Bans, logouts and connect
failures are recorded there with WhatsApp's reason code.

## Account risk

This engine uses whatsmeow, an unofficial client. WhatsApp's terms do not allow
unofficial clients, and WhatsApp can restrict or ban a number that uses one,
even at low message volume. Use a test number, never a number you can't afford
to lose. For production, use the official WhatsApp Business Cloud API.
