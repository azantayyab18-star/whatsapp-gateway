# Setup

Quick start with Docker (recommended):

1. Clone the repo.
2. `cp .env.example .env` and fill in real values (`POSTGRES_PASSWORD`,
   `JWT_SECRET`, `API_KEY_HASH_SECRET`, `WEBHOOK_SECRET_ENCRYPTION_KEY`).
3. `ASPNETCORE_ENVIRONMENT=Development docker compose up -d --build` starts postgres, the WhatsApp engine
   (`ENGINE_MODE=real`) and the API on `http://localhost:8080`. The API
   applies migrations on startup via the local override, which publishes PostgreSQL on loopback.
4. `docker compose exec api dotnet WhatsAppGateway.Api.dll create-api-key admin` prints your first API
   key (shown once).
5. Pair a phone: `./scripts/pair-whatsapp.ps1 -ApiKey <key>`. See
   [real-whatsapp-test-plan.md](real-whatsapp-test-plan.md) for the full
   walkthrough.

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

## Production

Select `docker-compose.yml` explicitly with `-f` to omit the local override. The base configuration keeps PostgreSQL on the Compose network and leaves startup migrations disabled. Set a signup policy with `GATEWAY_INVITE_CODE` or explicitly enable `GATEWAY_ALLOW_OPEN_REGISTRATION`.

```sh
docker compose -f docker-compose.yml build
docker compose -f docker-compose.yml run --rm api migrate-database
docker compose -f docker-compose.yml up -d
```
