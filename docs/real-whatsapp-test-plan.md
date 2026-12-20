# Real WhatsApp Test Plan

Requires Docker Desktop and a phone with WhatsApp that can link one more
companion device. Commands are PowerShell, run from the repo root. Use a
test contact you are comfortable messaging.

## 1. Start the stack

```powershell
docker compose up -d --build        # postgres, whatsapp-engine (ENGINE_MODE=real), api
docker compose logs -f whatsapp-engine api   # optional, in a second terminal
```

The API applies database migrations on startup (`Database__MigrateOnStartup`).
`.env` must define `POSTGRES_PASSWORD`, `JWT_SECRET`, `API_KEY_HASH_SECRET`, `API_KEY_ENCRYPTION_KEY` and
`WEBHOOK_SECRET_ENCRYPTION_KEY` (see `.env.example`).

## 2. Create an API key (once)

```powershell
docker compose run --rm api create-api-key admin
```

Copy the printed key; it is shown only once.

## 3. Pair the phone

```powershell
./scripts/pair-whatsapp.ps1 -ApiKey <key> -InstanceName my-phone
```

The script creates (or reuses) the instance, calls connect, opens the QR as a
PNG, follows QR rotation, and waits for `Connected`. On the phone:
**WhatsApp > Settings > Linked devices > Link a device**, then scan.

Check: status is `Connected` and `phoneNumber` is your number.

## 4. Send

```powershell
$h = @{ Authorization = "Bearer <key>" }
$id = "<instance id printed by the script>"
Invoke-RestMethod -Method Post -Uri http://localhost:8080/api/v1/instances/$id/messages/text -Headers $h `
  -ContentType application/json -Body '{"to":"923001234567","text":"hello from the gateway"}'
Invoke-RestMethod -Method Post -Uri http://localhost:8080/api/v1/instances/$id/messages/media -Headers $h `
  -ContentType application/json -Body '{"to":"923001234567","mediaUrl":"https://upload.wikimedia.org/wikipedia/commons/4/47/PNG_transparency_demonstration_1.png","caption":"test image"}'
Invoke-RestMethod -Method Post -Uri http://localhost:8080/api/v1/instances/$id/messages/document -Headers $h `
  -ContentType application/json -Body '{"to":"923001234567","mediaUrl":"https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf","fileName":"dummy.pdf","mimeType":"application/pdf"}'
```

Check: each response has `status: "Sent"`, the messages arrive on the
recipient's phone, and `GET /api/v1/instances/{instanceId}/messages/{messageId}` shows an
`externalMessageId`.

## 5. Receive

Reply from another phone (or have the test contact reply). Within a few
seconds:

```powershell
Invoke-RestMethod -Uri "http://localhost:8080/api/v1/instances/$id/messages?take=10" -Headers $h
```

Check: an `Inbound` message whose `remoteJid` is the sender's
`...@s.whatsapp.net` and whose `body` is the reply text. If a webhook is
registered for `message.received`, check its delivery too.

## 6. Restart persistence (no re-scan)

```powershell
docker compose restart whatsapp-engine
# wait ~10 s, then:
Invoke-RestMethod -Uri http://localhost:8080/api/v1/instances/$id/status -Headers $h
```

Check: `Connected` again without calling connect and without a new QR, and no
second linked device on the phone. Repeat with
`docker compose up -d --force-recreate whatsapp-engine`. The
`whatsapp-sessions` volume must survive; never run `docker compose down -v`
here.

## 7. Logout and re-pair

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:8080/api/v1/instances/$id/logout -Headers $h
```

Check: status is `LoggedOut` and the device disappears from the phone's
Linked devices. Then run step 3 again with the same instance name: a fresh QR
appears and pairing works.

Also try logging out from the phone (Linked devices > the device > Log out).
The engine detects it, wipes the session, and reports `LoggedOut`.

## 8. Isolation (optional, needs a second account)

Pair a second instance to a different number. Check that each instance's
status, sends, inbound messages and logout affect only that instance.

## Troubleshooting

- `docker compose logs whatsapp-engine` shows pairing failures, bans, stream
  replacement and logout reasons. Set `WHATSMEOW_LOG_LEVEL=INFO` (or `DEBUG`)
  in `.env` for whatsmeow's own logs.
- "session was opened by another client" means two engines are using the same
  session file. Run only one engine per session volume.
- QR keeps expiring: call connect again (or rerun the script). Each connect
  gives about 2.5 minutes of rotating codes.