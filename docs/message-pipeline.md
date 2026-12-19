# Message pipeline (Phase 8)

## Lifecycle

A message's `Status` moves through this state machine:

```
Pending → Sent                          (engine confirmed the send)
Pending → Queued → Sent                 (transient engine failure, retried, then succeeded)
Pending → Queued → Queued → ... → Failed  (transient failures exhausting MaxAttempts)
Pending → Failed                        (a permanent failure — no retry attempted at all)
```

`SendTextAsync`/`SendMediaAsync`/`SendDocumentAsync` (`MessageService`)
always persist the message as `Pending` and make one synchronous send
attempt through `IWhatsAppEngine` before returning — this existing,
tested behavior from Phase 6 is unchanged. Only what happens *after* a
failed attempt is new in Phase 8: a **transient** engine failure
(`ErrorCodes.WhatsAppEngineUnavailable` — timeouts, connection failures,
5xx) schedules a retry (`Status = Queued`, `NextAttemptAt` set, exponential
backoff) instead of failing outright; every other failure (a rejected
request, the instance not being connected, the engine having no session at
all) goes straight to `Failed`, since resending the identical request
can't change that outcome.

`MessageProcessingWorker` (a `BackgroundService`) polls for `Queued`
messages whose `NextAttemptAt` is due, safely claims them (PostgreSQL
`FOR UPDATE SKIP LOCKED` — see `IMessageRepository.ClaimDueForRetryAsync`,
the same pattern as Phase 7's `WebhookDeliveryRepository.ClaimDueAsync`),
and retries each one through `IMessageService.RetryPendingAsync`, which
re-verifies the instance is still connected before calling the engine again
(connectivity can change between attempts) and applies the exact same
success/retry/terminal-failure state machine as the original attempt.

A claim that's never completed (the worker crashed or was killed
mid-retry) expires after a configurable lease
(`MessageWorker:LockLeaseSeconds`, default 60s) and becomes claimable again
automatically.

## Idempotency

An optional `ClientMessageId` on `SendTextRequest`/`SendMediaRequest` lets a
caller safely retry an ambiguous request (e.g. after a client-side timeout
where it's unclear whether the original request actually went through)
without risking a duplicate WhatsApp send:

- Omitted (the default): behaves exactly as before Phase 8 — every call
  sends a new message, no deduplication. Existing callers are unaffected.
- Supplied: a retry with the identical `(instance, ClientMessageId)` pair
  returns the original message's current state instead of sending again.
  This is checked *before* the instance-connectivity check — a replay
  reflects what already happened, so it must not fail just because the
  instance has since disconnected.

Uniqueness is enforced by a database constraint (a filtered unique index on
`(InstanceId, ClientMessageId) WHERE ClientMessageId IS NOT NULL` — see
`MessageConfiguration`), not only by an application-level check-then-insert.
Two genuinely concurrent requests carrying the same key both attempt the
insert (`IMessageRepository.TryAddAsync`); the database allows exactly one
to succeed, and the other transparently returns the winner's message
instead of erroring or sending a second time.

## Retry & error classification

See `docs/whatsapp-engine.md` for the underlying HTTP-status mapping. The
only distinction that matters for retry purposes:

| Error code | Transient? | Why |
|---|---|---|
| `WhatsAppEngineUnavailable` | Yes | Timeout, connection refused, or an engine 5xx — may well succeed if retried. |
| `EngineSessionNotFound` | No | The engine has no session at all for this instance (e.g. it restarted) — resending won't create one. |
| `EngineInstanceNotConnected` | No | The engine's own connectivity check rejected the request. |
| `EngineRequestRejected` | No | The engine understood and rejected the request itself. |
| `InstanceNotConnected` (this service's own pre-send check) | No | Same reasoning, checked before ever calling the engine. |

Retries use exponential backoff (15s base, doubling, capped at 30 minutes)
up to `MessageWorker:MaxAttempts` (default 5, inclusive of the original
synchronous attempt) — no infinite retry loops.

## Configuration

`appsettings.json` → `MessageWorker`: `PollIntervalSeconds`, `BatchSize`,
`LockLeaseSeconds`, `MaxAttempts`. Same shape as `WebhookWorker` (Phase 7).
The worker can be disabled entirely via `BackgroundWorkers:Enabled=false`
(used by the integration test factories to stay hermetic).

## What this does not do

- It does not make the *first* send attempt asynchronous — that stays
  synchronous by design (see "Lifecycle" above); only retries of a
  transient failure go through the worker.
- Retried media messages do not currently re-supply `FileName`/`MimeType`
  (these aren't persisted on `Message` — only `Body`/`MediaUrl` are). A
  retried media send passes `null` for both; most receivers can still infer
  a MIME type from the URL/content. Persisting them is a reasonable Phase 9
  follow-up if this proves to matter in practice.
- Inbound message status (delivered/read receipts) is out of scope here —
  see Phase 7's `IEngineEventProcessor` for the existing inbound-event
  pipeline this could eventually extend into.

The engine poller acknowledges an event after successful processing or deliberate discard of an invalid payload or unknown instance. A processing failure stops the batch at that event and retries it next poll. After five failures the poller logs an error and discards the event so later messages can proceed. Inbound external message IDs prevent duplicate message rows on replay.
