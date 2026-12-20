# WhatsApp Gateway

<img src="dashboard/public/whatsapp-gateway-logo.svg" alt="WhatsApp Gateway logo" width="72" height="72" />

A self-hosted developer testing service with a React dashboard, an ASP.NET Core API, PostgreSQL and a Go WhatsApp engine. Each developer has their own account, linked devices, API keys, messages and webhooks.

## Run locally

1. Install Docker with Compose. Copy `.env.example` to `.env`. Set your database password and generate independent secrets for `JWT_SECRET`, `API_KEY_HASH_SECRET`, `API_KEY_ENCRYPTION_KEY` and `WEBHOOK_SECRET_ENCRYPTION_KEY` with `openssl rand -base64 32`. Use `ENGINE_MODE=real` to link a phone or `simulated` for engine tests.
2. For local development, run `ASPNETCORE_ENVIRONMENT=Development docker compose up --build -d`. The local override applies database migrations and maps PostgreSQL to loopback. Without the environment override, the API defaults to Production and requires a signup policy.
3. Open **http://localhost:8080** and create an account. Under **Connections**, create an instance, click **Connect WhatsApp**, then scan its QR from **Linked devices** on your phone.
4. Under **API keys**, create a key under the paired instance. Use **Copy API key** and **Copy instance ID** in the dashboard. Under **Messages**, choose your instance and either send immediately or select a local delivery time. Keep the instance paired and the gateway running for automatic sends.

Admins use the same sign-in page. Register the intended account first, then run the following on the host and sign in again. Verify the account belongs to you before granting the role.

```sh
docker compose exec api dotnet WhatsAppGateway.Api.dll promote-admin your-email@example.com
```

The admin overview shows registered accounts, instance counts and queued messages. A newly registered account always starts as a developer. Upgrades put pre-existing single-tenant data and keys in a separate legacy workspace. Existing keys and the `create-api-key` bootstrap command continue to use that workspace.

## Connect your project

Open **Developer guide** in the dashboard for copyable examples in Python, .NET, Java, Node.js, PHP, Go, Ruby, and curl. Use **Test a key in your browser** under API keys, or open **http://localhost:8080/test-key** locally. The test page puts the pasted key in the API request header and reports its instance without sending anything.

An **instance key** works only on its own message routes and `GET /api/v1/key-test`. A **full account key** or **dashboard access token (JWT)** can access other workspace routes, including instance management. Sign in to create instance keys or reveal secrets. Admin actions require an admin JWT.

Copy a new key at creation. When reveal is enabled, the owner can enter their current password to see a stored key for 30 seconds. Replace keys that have no stored copy.

## Send from your project

Set `GATEWAY_URL`, `INSTANCE_ID` and `GATEWAY_KEY` in your application's environment. Use the instance ID shown under Connections and the key shown at creation.

```sh
curl "$GATEWAY_URL/api/v1/instances/$INSTANCE_ID/messages/text" \
  -H "Authorization: Bearer $GATEWAY_KEY" -H 'Content-Type: application/json' \
  -d '{"to":"923001234567","text":"Testing the gateway","clientMessageId":"test-001"}'
```

For a scheduled send, include a future ISO 8601 `scheduledAt` with a UTC offset, such as `"2030-05-20T09:00:00+05:00"`. Text, image and document requests accept this field. The response contains a message ID and status. Poll `GET /api/v1/instances/{instanceId}/messages/{messageId}` to read the result. Reuse the same client message ID when retrying a submission.

Set `MESSAGE_ID` to the `data.messageId` from the send response. Use the same instance and key to check `data.status`.

```sh
curl "$GATEWAY_URL/api/v1/instances/$INSTANCE_ID/messages/$MESSAGE_ID" \
  -H "Authorization: Bearer $GATEWAY_KEY"
```

PostgreSQL persists queued messages. The worker picks them up on its first poll after their due time (five seconds between polls by default). After downtime, it processes overdue messages when the service returns. A disconnected device can cause a send to fail. The history shows its status and error. Delivery timing also depends on queue load and WhatsApp connectivity.

Outbound delivery is at least once. If WhatsApp accepts a message and the API crashes before it saves the result, the recovery worker can retry the message and cause a duplicate. The worker sweeps interrupted pending messages after five minutes by default. Set `MessageWorker__PendingRecoveryMinutes` to change that threshold.

## Development and deployment

- Run the C# suite with `dotnet test WhatsAppGateway.sln` using .NET 10 and Docker for the integration tests. Run the engine tests from `whatsapp-engine` with `go test ./...`.
- CI runs the .NET and Go suites, builds the dashboard, and builds both Docker images on pushes and pull requests.
- Build React from `dashboard` with `npm ci && npm run build`. Compose serves these assets from the API. For local development outside Docker, copy the contents of `dashboard/dist` into `src/WhatsAppGateway.Api/wwwroot`.
- See the [Oracle and Vercel deployment guide](docs/oracle-vercel.md), [API reference](docs/API.md) and [real-device test plan](docs/real-whatsapp-test-plan.md).
