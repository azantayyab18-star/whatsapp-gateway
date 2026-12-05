# Architecture

The .NET API owns authentication, validation, business rules, PostgreSQL
persistence, application retry/idempotency, and webhook delivery. It calls
`IWhatsAppEngine`, implemented by `WhatsMeowEngineClient`, over the internal
Docker network.

The Go service owns one whatsmeow client per gateway instance. Each client has
an isolated SQLite device store at `WHATSAPP_SESSION_DIR/<instance-id>.db`.
The store is mounted on the `whatsapp-sessions` Docker volume, so pairing
survives process and container restarts.

QR, connection state, outgoing WhatsApp sends, incoming events, and logout are
handled by whatsmeow. Incoming events are normalized onto the existing
`GET /internal/events` queue, then persisted and dispatched by the existing
.NET event processor and webhook workers.
