# Setup

Quick start with Docker (recommended):

1. Clone the repo.
2. `cp .env.example .env` and fill in real values (`POSTGRES_PASSWORD`,
   `JWT_SECRET`, `API_KEY_HASH_SECRET`, `WEBHOOK_SECRET_ENCRYPTION_KEY`).
3. `docker compose up -d --build` starts postgres, the WhatsApp engine
   (`ENGINE_MODE=real`) and the API on `http://localhost:8080`. The API
   applies migrations on startup.
4. `docker compose run --rm api create-api-key admin` prints your first API
   key (shown once).
5. Pair a phone: `./scripts/pair-whatsapp.ps1 -ApiKey <key>`. See
   [real-whatsapp-test-plan.md](real-whatsapp-test-plan.md) for the full
   walkthrough.

Running pieces outside Docker:

- Engine: `cd whatsapp-engine && go run ./cmd/server` (pure Go, no CGO).
  Sessions go to `./data/sessions` unless `WHATSAPP_SESSION_DIR` is set.
- API: `docker compose up -d postgres`, then
  `dotnet ef database update --project src/WhatsAppGateway.Infrastructure --startup-project src/WhatsAppGateway.Api`,
  then `dotnet run --project src/WhatsAppGateway.Api` with
  `WhatsAppEngine__BaseUrl=http://localhost:8081`.

Tests:

- `cd whatsapp-engine && go test ./...`
- `dotnet test` (integration tests need Docker; they run the engine with
  `ENGINE_MODE=simulated`).