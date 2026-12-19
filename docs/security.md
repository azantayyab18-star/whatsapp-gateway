# Security

Planned controls (see section 13 of the build spec): HTTPS, API key auth,
rate limiting, input validation, request size limits, secure headers, CORS,
structured/audit logging, secrets via environment variables only, safe file
uploads, SSRF protection for media URLs, and HMAC-signed webhooks with replay
protection. Implemented incrementally; this doc tracks what's actually live
as of each phase rather than the full target state.

## Webhook secrets (Phase 7)

Phase 4 originally stored each webhook's secret as a one-way SHA-256 hash
(`Webhook.SecretHash`). That turned out to be a dead end: signing an
outgoing delivery with HMAC requires the *plaintext* secret at delivery
time, and a one-way hash can never be reversed to recover it.

Phase 7 replaces that with reversible, authenticated encryption:
**AES-256-GCM** (`AesGcmWebhookSecretProtector`, implementing
`IWebhookSecretProtector`). The plaintext secret is never itself stored —
only its ciphertext, still in the same `Webhook.SecretHash` column (the
column/field name is unchanged for backward compatibility; only what it
holds has changed — see that property's doc comment). GCM is
*authenticated* encryption, so a tampered or corrupted stored value throws
on decryption rather than silently producing garbage that would then get
used as a signing key.

**Key management.** The encryption key is a 32-byte (AES-256), base64
encoded value, supplied only via configuration/environment —
`WebhookSecurity:EncryptionKeyBase64` (or its `WebhookSecurity__EncryptionKeyBase64`
env-var form), or `WEBHOOK_SECRET_ENCRYPTION_KEY` as an alternative env var
name. It is never hard-coded and never committed — `appsettings.json`
ships with it blank. Generate one with:

```
openssl rand -base64 32
```

If no key is configured, `AesGcmWebhookSecretProtector`'s constructor
throws immediately the first time a webhook is registered or a delivery is
signed — a fail-fast, rather than silently running unencrypted or with a
guessable key.

**Key rotation.** Rotating this key invalidates every *previously stored*
webhook secret — they can no longer be decrypted with the new key. There
is no re-encryption/versioning mechanism yet (out of Phase 7's scope); a
rotation today means every existing webhook must be re-registered with a
fresh secret after the key changes. A future phase could add key
versioning (storing which key version encrypted each secret) if rotation
without re-registration becomes a real requirement.

## Webhook delivery signing (Phase 7)

Every outgoing delivery (`HttpWebhookDeliverySender`) is signed with
HMAC-SHA256 over the exact request body bytes, using the webhook's
decrypted secret as the HMAC key:

- `X-Webhook-Signature: sha256=<hex-encoded HMAC-SHA256 of the body>`
- `X-Webhook-Event: <event type>`, e.g. `message.received`
- `X-Webhook-Delivery: <WebhookDelivery id>` — stable across retries of the
  *same* delivery attempt sequence, so a subscriber can de-duplicate
  retried attempts on their own end if they choose to.

A subscriber verifies authenticity by recomputing the same HMAC over the
raw body they received, using the secret they were given at registration
time, and comparing it to the header — never comparing secrets directly.

## SSRF protection for webhook URLs (Phase 7)

Two layers, because a hostname's DNS answer can change between when a
webhook is registered and any later delivery attempt (DNS rebinding):

1. **Registration time** (`RegisterWebhookRequestValidator`): rejects a
   literal IP host that's loopback, link-local, or private-use
   (RFC1918/RFC4193) outright — a validator shouldn't perform DNS I/O, so
   this only catches the literal-IP case (e.g. someone registering
   `https://169.254.169.254/`).
2. **Delivery time** (`HttpWebhookDeliverySender`, via the shared
   `SsrfGuard` helper): resolves the hostname fresh before every dial and
   re-checks the resolved address(es) against the same disallowed ranges —
   this is the check that actually matters, since it runs against
   whatever the URL resolves to *right now*, not at registration time.

Both HTTPS-only (already enforced since Phase 4) and this range check
together are "practical, not exhaustive" by design (Step 20's own
framing): they block the obvious/high-value SSRF targets (loopback,
private ranges, and specifically the `169.254.169.254` cloud metadata
address) without needing an explicit allowlist that would make real
production webhook endpoints painful to register.

## Retry policy & terminal failures (Phase 7)

`WebhookDeliveryService` classifies every delivery attempt's outcome as
either transient (worth retrying: timeouts, connection failures, HTTP 408,
429, or 5xx) or permanent (a 4xx the subscriber returned deliberately —
resending the identical payload won't change that). Transient failures get
exponential backoff (30s doubling up to a 1-hour cap) up to a configurable
maximum attempt count (`WebhookWorker:MaxAttempts`, default 8); permanent
failures go terminal on the very first attempt. Either way, no delivery
retries forever.

## Concurrent delivery claiming (Phase 7)

`WebhookDeliveryRepository.ClaimDueAsync` uses PostgreSQL's
`FOR UPDATE SKIP LOCKED` inside a single short statement, so multiple
worker processes can poll for due deliveries concurrently without ever
double-claiming the same row, and without holding a lock for longer than
the instant it takes to mark rows as claimed. A claim that's never
completed (the worker crashed or was killed mid-attempt) expires after a
configurable lease (`WebhookWorker:LockLeaseSeconds`, default 60s) and
becomes claimable again automatically — no manual intervention or
"stuck job" state.

## What's not covered yet

- Webhook secret key rotation/versioning (see above).
- Replay protection beyond the signature itself (no timestamp/nonce
  freshness window yet — a captured, valid signed request could in
  principle be replayed to the subscriber's endpoint within its own
  processing window; the subscriber's own idempotency handling via
  `X-Webhook-Delivery` is the current mitigation).
- Rate limiting, request size limits, and secure headers/CORS remain as
  listed in the "Planned controls" note above — unchanged by Phase 7.

## WhatsApp engine sessions

The Go engine is internal-only and has no published Docker port. Each gateway
instance maps to a UUID-validated SQLite file below
`WHATSAPP_SESSION_DIR`; arbitrary filesystem paths and path traversal are not
accepted. The session directory is a persistent Docker volume and must be
protected with host/container filesystem permissions.

QR values, device credentials, authorization headers, media contents, and
message bodies are not logged. Media retrieval is restricted to HTTP(S),
blocks private, loopback, link-local, and unspecified addresses after DNS
resolution, and is limited to 50 MiB. Application retry and idempotency stay
in .NET so the Go engine cannot create a second delivery loop.

Set `API_KEY_HASH_SECRET` to an independent random secret of at least 32 bytes and retain it across deployments. The gateway stores an HMAC-SHA256 digest of each API key's secret. It upgrades existing SHA-256 digests on successful authentication. Replacing the configured secret invalidates keys that already use HMAC and those keys must be reissued.

Open registration returns HTTP 409 for a duplicate email, which can reveal that an account exists. Deployments that need to restrict registration can require an invite.

Access tokens expire within 15 minutes. The API caches account status and role for 30 seconds. Reuse of a refresh token marked as rotated revokes the account's active refresh tokens. Rotation markers are recorded for rotations made after this upgrade.

The API and Vercel dashboard apply browser security headers, including a same-origin content security policy with data images for pairing QR codes. Caddy adds HSTS at the HTTPS entry point. Vercel rewrites API calls under the dashboard origin.
