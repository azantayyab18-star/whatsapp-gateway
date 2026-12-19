# whatsapp-engine (Go)

Internal-only service (`whatsapp-engine/`) — never exposed publicly (no
published port in docker-compose.yml). Only the .NET API talks to it, over
the Docker network, via `WhatsMeowEngineClient` (Infrastructure) behind the
`IWhatsAppEngine` interface (Application). The .NET application layer never
depends on anything Go-specific — only on that interface — so the engine
behind it can be swapped without touching Application/API code.

The production Go engine uses `go.mau.fi/whatsmeow` and its SQL-backed device
store. The selected version is the pinned pseudo-version in
`whatsapp-engine/go.mod`. Each instance ID is validated as a UUID and maps to
one SQLite file under `WHATSAPP_SESSION_DIR`; no session credentials are kept
only in memory.

## HTTP contract

Routes (see `internal/api/router.go`):

```
POST /internal/instances/{id}/create
POST /internal/instances/{id}/connect
GET  /internal/instances/{id}/qr
GET  /internal/instances/{id}/status
POST /internal/instances/{id}/send-text
POST /internal/instances/{id}/send-media
POST /internal/instances/{id}/logout
GET  /internal/events?take=50                            (peek at oldest events)
POST /internal/events/ack                                (acknowledge through upToId)
GET  /internal/health
```

Failure responses distinguish (Phase 8, Step 10): `404` when the engine has
no session for the instance, `409` when the instance exists but isn't
connected, and any other non-2xx (including all 5xx) falls back to a
generic transient failure. `WhatsMeowEngineClient` maps these to
`ErrorCodes.EngineSessionNotFound`, `ErrorCodes.EngineInstanceNotConnected`,
`ErrorCodes.EngineRequestRejected`, and `ErrorCodes.WhatsAppEngineUnavailable`
respectively — only the last of these is treated as transient/retryable
anywhere in the .NET application (see `docs/message-pipeline.md`).

QR values are emitted by whatsmeow and are never logged. Pairing completion,
connection loss, logout, and inbound messages arrive through event handlers.
The Go event queue remains an internal transport; the .NET application still
owns durable message persistence, idempotency, and webhook retries.

The gateway polls events in FIFO order and acknowledges the contiguous processed prefix through the last event's ID. Repeated reads return the same unacknowledged events. The queue lives in memory and drops the oldest event at capacity, logging a cumulative drop counter. An engine restart clears the queue.
