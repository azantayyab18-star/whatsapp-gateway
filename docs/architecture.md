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

## Deployment constraints

Run one API instance and one Go engine instance. The API hosts its own
message, event and webhook workers and keeps its request rate counters in
memory. The engine owns the WhatsApp sessions and keeps its event queue in
memory. Pending events can be lost if the engine restarts or its queue fills.

Scaling the API needs shared rate limits and coordinated worker ownership,
especially for the engine event consumer. Scaling the Go engine needs
explicit routing to the process that owns each WhatsApp session, along with
a durable event queue and one active owner for each session.
