# Gateway API

The base path is `/api/v1`. Successful requests return `{"success":true,"data":...}`. Application errors include an HTTP status and `error.code` and `error.message`. The Swagger UI at `/swagger` lists the endpoints when the API runs in Development.

| Method and path | Purpose |
| --- | --- |
| POST /auth/register | Create a developer account with email, displayName and password (12–128 characters). Supply inviteCode when the host requires it. |
| POST /auth/login | Sign in with email and password. Registration and login return accessToken, refreshToken and user, including user.isAdmin. |
| POST /auth/refresh | Exchange refreshToken for a new access token and refresh token. |
| GET /auth/me | Read the signed-in account. |
| POST /auth/logout | Revoke the supplied refreshToken. An issued access token expires at accessTokenExpiresAt. |
| GET /admin/users | Read account and queue totals per user. Requires an admin access token. |
| POST, GET /api-keys | Sign in to create an instance key with name, instanceId and optional expiresAt, or list your keys. Lists show prefixes and instance IDs. |
| POST /api-keys/{id}/reveal | Send `{"password":"<current password>"}` with the owner’s JWT to retrieve a stored active key. |
| GET /key-test | Verify an API key and return its instance without sending a message. |
| POST /api-keys/{id}/revoke | Revoke a key. |
| POST, GET /instances | Create an instance with name, or list your instances. |
| POST /instances/{id}/connect | Start pairing. Retrieve /instances/{id}/qr and poll /instances/{id}/status until Connected. |
| POST /instances/{id}/logout | Disconnect the paired device. |
| POST /instances/{instanceId}/messages/text | Send to a recipient using to and text. |
| POST /instances/{instanceId}/messages/media or /document | Send to a recipient using to and an HTTPS mediaUrl. |
| GET /instances/{instanceId}/messages | List messages, most recent first, with optional skip and take. |
| GET /instances/{instanceId}/messages/{messageId} | Read an individual message, including status, errorMessage and nextAttemptAt. |

Send the dashboard access token or project API key as `Authorization: Bearer <token>` to workspace endpoints. Use HTTPS outside local development.

| Credential | Access |
| --- | --- |
| Instance API key | Send, list and poll messages for its own instance, plus `GET /api/v1/key-test`. |
| Full account API key | Workspace endpoints across owned instances, including account-wide message lookup and key testing. |
| Dashboard access token (JWT) | Workspace management, including instance key creation and password-protected reveal. Admin endpoints require the admin role. Key testing requires an API key. |

## Poll a message

Keep `data.messageId` from the send response. Call `GET /api/v1/instances/{instanceId}/messages/{messageId}` with the same Bearer header and read `data.status`. With an instance key, another instance’s route or the account-wide lookup returns HTTP 403. A message from a different instance under the same account returns HTTP 404 when requested through the key’s own route.

## Reveal an API key

Send `POST /api/v1/api-keys/{id}/reveal` with the signed-in owner’s JWT and a JSON body containing `{"password":"<current password>"}`. The ID is the key record ID from the list. A successful response contains `data.plaintextKey`. Keep it out of logs, URLs and browser storage.

A wrong password returns HTTP 403 and counts toward the default five attempts per user per minute. HTTP 429 includes `RATE_LIMITED` and `Retry-After`. Operators can set `RateLimiting:KeyReveal:PermitLimit` and `RateLimiting:KeyReveal:WindowSeconds`. Authenticated attempts, including failures, are audited with the user ID, key ID, client IP and outcome.

Set an independent `API_KEY_ENCRYPTION_KEY` for the API, as described in [security](security.md). `ApiKeySecurity:AllowReveal` defaults to true. Setting it to false enables the safest mode, showing new secrets once at creation. Disabled reveal or an unavailable stored copy returns HTTP 409 with `KEY_REVEAL_UNAVAILABLE`.

## Sending and quotas

Recipients use international digits without a leading plus sign. Supply an optional future `scheduledAt` (ISO 8601, with UTC offset) to queue either text or media. A repeated `clientMessageId` within the same instance returns the original message.

Message submissions count toward the account's daily outbound quota when the gateway creates the message, including scheduled messages. The quota resets at midnight UTC. A submission above the quota returns HTTP 429 with `RATE_LIMITED`. Reusing a message ID through `clientMessageId` leaves the quota unchanged. Creating an instance above the account limit returns HTTP 409 with `INSTANCE_LIMIT_REACHED`. Both quotas apply to administrators. New accounts default to two instances. Operators can change the account limit. Each instance supports two active keys. A third active key returns HTTP 409 with `INSTANCE_KEY_LIMIT_REACHED`.

Request rate limits default to 10 login and refresh attempts per minute per IP, 5 signup attempts per hour per IP, and 30 send requests per minute per account. Keys and access tokens for the same account share the send limit. A request rate limit returns HTTP 429 with `RATE_LIMITED` and a `Retry-After` header in seconds. Configure `PermitLimit` and `WindowSeconds` under `RateLimiting:LoginAndRefresh`, `RateLimiting:Registration` or `RateLimiting:Messages`.

List endpoints that accept `take` clamp it to 1–200 and default to 50. An endpoint with `skip` treats a negative value as zero.

Webhooks include `X-Webhook-Timestamp` in Unix seconds, `X-Webhook-Event` and `X-Webhook-Delivery`. Verify `X-Webhook-Signature` as the hex HMAC-SHA256 of the timestamp, a period, and the raw request body. Reject timestamps more than five minutes from your clock and deduplicate using the delivery ID. `X-Webhook-Signature-Legacy` provides the body-only signature for one release.
