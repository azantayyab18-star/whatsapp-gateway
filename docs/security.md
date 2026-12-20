# Security

The gateway enforces workspace ownership, account quotas, and request rate
limits. Production requires an invite code unless the operator explicitly
enables open registration. Authentication and request logging share the
client IP provided by the configured trusted proxy chain.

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

Both encryption key rings are validated at startup, including during CLI commands.

**Key rotation.** New ciphertext includes a key ID prefix, such as `v1:`. The active key ID defaults to `v1` and can be set with `WebhookSecurity__CurrentKeyId`. Deploy the new key and ID alongside the old key in `WebhookSecurity__PreviousKeys__v1`. Unprefixed secrets use the current key by default. Set `WebhookSecurity__LegacyKeyId=v1` if unprefixed secrets still use the old key. Pass these variables to the API process or add them to the Compose environment.

Apply migrations, stop the previous API, and run the API container with `rotate-webhook-secrets` using the new configuration. The command rewrites stale ciphertext in one transaction. Start the API with the new configuration and remove the previous key from active configuration once rotation is complete. Retain earlier keys with backups that still use them.

## Webhook delivery signing

- `X-Webhook-Timestamp` contains Unix seconds.
- `X-Webhook-Signature` contains `sha256=` followed by the hex HMAC-SHA256 of `{timestamp}.{body}` using the raw request body bytes.
- `X-Webhook-Signature-Legacy` carries the body-only signature for one release.
- `X-Webhook-Event` names the event and `X-Webhook-Delivery` identifies the delivery across retries.

Subscribers should reject timestamps more than five minutes from their clock, compare signatures in constant time, and deduplicate accepted requests by delivery ID. Verify the timestamped signature when both signatures are present.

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

Search and reporting for abuse across deployments, and shared request quotas across replicated gateways.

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

## Instance API key reveal

Set `API_KEY_ENCRYPTION_KEY` (or `ApiKeySecurity:EncryptionKeyBase64`) to an
independent random 32-byte base64 value generated with `openssl rand -base64 32`.
The API rejects shared key material across the two rings, including previous keys.
The safest mode is `ApiKeySecurity__AllowReveal=false`. New secrets appear once at
creation and only the digest is retained. Existing encrypted copies stay disabled
until re-enabled. Revocation clears the encrypted copy.

By default, `ApiKeySecurity:AllowReveal` is true. Only the signed-in owner can
reveal an active stored key with their current password. The default limit is
five attempts per user per minute, including wrong passwords. Configure positive
`PermitLimit` and `WindowSeconds` under `RateLimiting:KeyReveal`. Audit records
include user, key ID, client IP and outcome for authenticated attempts, creation
and revocation. Pass keys in the Authorization header and keep them out of URLs.

**Migration and rotation.** Keep the old webhook keys available until you run
`docker compose run --rm api rotate-api-key-envelopes` after migrations.
Reveal tries the dedicated ring first, then the webhook ring for legacy copies.
The command verifies each envelope against its key ID, rewrites stale copies in
one transaction and prints the count. Repeating it skips current copies.
Digest-only keys cannot be recovered. `rotate-webhook-secrets` now handles only webhooks.

For subsequent rotations, change `ApiKeySecurity__CurrentKeyId` and `API_KEY_ENCRYPTION_KEY`
together. Supply the old value to the API and rotation command as
`ApiKeySecurity__PreviousKeys__v1` (replace `v1` with the old ID). Set
`ApiKeySecurity__LegacyKeyId` for unprefixed copies. Add these variables to the
Compose environment or secret store. Stop old writers, run the same envelope
command and restart the API before removing previous keys. Keep the corresponding
keys for encrypted backups.
