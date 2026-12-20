# Setup

Quick start with Docker (recommended):

1. Clone the repo.
2. `cp .env.example .env` and fill in real values (`POSTGRES_PASSWORD`,
   `JWT_SECRET`, `API_KEY_HASH_SECRET`, `API_KEY_ENCRYPTION_KEY`, `WEBHOOK_SECRET_ENCRYPTION_KEY`).
   Generate each secret separately with `openssl rand -base64 32`. Keep the API key encryption
   key independent of webhook keys. The Oracle override inherits these variables from the base file.
   Set `ApiKeySecurity__AllowReveal=false` for the safest show-once mode.
3. `ASPNETCORE_ENVIRONMENT=Development docker compose up -d --build` starts postgres, the WhatsApp engine
   (`ENGINE_MODE=real`) and the API on `http://localhost:8080`. The API
   applies migrations on startup via the local override, which publishes PostgreSQL on loopback.
4. `docker compose exec api dotnet WhatsAppGateway.Api.dll create-api-key admin` prints your first API
   key (shown once).
5. Pair a phone: `./scripts/pair-whatsapp.ps1 -ApiKey <key>`. See
   [real-whatsapp-test-plan.md](real-whatsapp-test-plan.md) for the full
   walkthrough.

When upgrading, retain the original webhook key and set the new `API_KEY_ENCRYPTION_KEY`
before starting the API. After migrations, run `docker compose run --rm api rotate-api-key-envelopes`
with the new image before retiring any webhook key. See [security](security.md) for rotation.

Running pieces outside Docker:

- Engine: `cd whatsapp-engine && go run ./cmd/server` (pure Go, no CGO).
  Sessions go to `./data/sessions` unless `WHATSAPP_SESSION_DIR` is set.
- API: `docker compose up -d postgres`, then
  `dotnet ef database update --project src/WhatsAppGateway.Infrastructure --startup-project src/WhatsAppGateway.Api`,
  then `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/WhatsAppGateway.Api` with
  `WhatsAppEngine__BaseUrl=http://localhost:8081`.

Tests:

- `cd whatsapp-engine && go test ./...`
- `dotnet test` (integration tests need Docker; they run the engine with
  `ENGINE_MODE=simulated`).

## Account limits

New accounts default to two instances and 100 outbound messages per UTC day.
To change both limits for an active user, run the following command with positive integers.

~~~sh
docker compose exec api dotnet WhatsAppGateway.Api.dll set-user-limits developer@example.org --max-instances 5 --daily-messages 250
~~~

The next creation or send uses the updated limits. Lowering a limit preserves existing instances and messages.

## Production

Select `docker-compose.yml` explicitly with `-f` to omit the local override. The base configuration keeps PostgreSQL on the Compose network and leaves startup migrations disabled. Set a signup policy with `GATEWAY_INVITE_CODE` or explicitly enable `GATEWAY_ALLOW_OPEN_REGISTRATION`.

```sh
docker compose -f docker-compose.yml build
docker compose -f docker-compose.yml run --rm api migrate-database
docker compose -f docker-compose.yml up -d
```
