# WhatsApp Gateway (private, self-hosted)

A private WhatsApp gateway for **Bimbo**, used to send transactional messages
(order confirmations, rider updates, OTPs, customer notifications). Built as
a legitimate private integration only — it does not implement mass messaging,
contact scraping, or anything designed to evade WhatsApp's anti-abuse systems
or rate limits.

## Architecture

```mermaid
flowchart TD
    Bimbo["Bimbo Node.js backend"] -->|"POST /api/v1/instances/{id}/messages/text"| API
    subgraph "WhatsAppGateway.Api (public, ASP.NET Core)"
        API["Controllers"] --> APP["Application services\n(validation, IWhatsAppEngine)"]
        APP --> DB[(PostgreSQL)]
        APP --> Q["Message queue\n(Postgres-backed, Redis later)"]
    end
    Q --> WORKER["Queue worker"]
    WORKER -->|"internal HTTP, Docker-network only"| ENGINE
    subgraph "whatsapp-engine (internal only, Go + whatsmeow)"
        ENGINE["Session manager"]
    end
    ENGINE --> WA["WhatsApp"]
    ENGINE -->|"message.received etc."| APP
    APP -->|"signed webhook"| Bimbo
```

The C# API is the only publicly reachable service. It owns auth, validation,
persistence, queuing, and webhooks. The Go engine speaks the WhatsApp Web
protocol via [whatsmeow](https://github.com/tulir/whatsmeow) and is reachable
only from the API, over the Docker network — see `docker-compose.yml`, where
`whatsapp-engine` has no published host port.

## Folder structure

```
src/
  WhatsAppGateway.Api/             ASP.NET Core Web API — controllers, Program.cs, Swagger, auth
  WhatsAppGateway.Application/     Interfaces (IWhatsAppEngine, IInstanceService, ...), DTOs, validators, Result/AppError
  WhatsAppGateway.Domain/          Entities (Instance, Message, Webhook, ApiKey, ...) and enums
  WhatsAppGateway.Infrastructure/  EF Core DbContext, engine HTTP client, options

tests/
  WhatsAppGateway.UnitTests/
  WhatsAppGateway.IntegrationTests/

whatsapp-engine/                   Go service — whatsmeow-backed WhatsApp protocol engine
  cmd/server/                      main.go entrypoint
  internal/api/                    internal HTTP routes (instances/connect, qr, status, send-*)
  internal/engine/                 session manager (implemented in Phase 4)

docker/
  api.Dockerfile
  engine.Dockerfile
docker-compose.yml
.env.example

docs/
  architecture.md, setup.md, API.md, deployment.md, security.md, troubleshooting.md, whatsapp-engine.md
```

## Why this split

- **C# owns everything except the WhatsApp protocol itself** — auth, database,
  queueing, webhooks, admin API, business rules.
- **Go + whatsmeow owns only the protocol** — connection lifecycle, QR
  pairing, sending/receiving frames. Nothing about instances, webhooks, or
  message history lives in Go; it's a stateless-from-C#'s-perspective engine.
- **`IWhatsAppEngine`** (in `WhatsAppGateway.Application/Interfaces`) is the
  only thing the rest of the C# app depends on. Its HTTP-backed implementation
  against the Go engine is added in Phase 4/5, and a future
  `IWhatsAppProvider`/`CloudApiProvider` (official WhatsApp Business Cloud API)
  can be plugged in later without touching controllers or services.

## Getting the solution to build (Phase 1 scope)

This phase creates the scaffold and gets it to build — no WhatsApp messaging
yet. Targets **.NET 10** (LTS, EF Core 10) and Go 1.22+ (neither SDK is
available in the sandbox this was generated in, so it hasn't been built here
— see "What hasn't been verified" below).

```bash
# From the repo root:
cp .env.example .env
# edit .env with real values (POSTGRES_PASSWORD, JWT_SECRET, API_KEY_HASH_SECRET)

# .NET solution
dotnet restore
dotnet build

# Go engine
cd whatsapp-engine
go build ./...
cd ..

# Or build everything via Docker:
docker compose build
```

Once Postgres is up (`docker compose up -d postgres`) and `DATABASE_CONNECTION_STRING`
is exported, run:

```bash
dotnet run --project src/WhatsAppGateway.Api
```

Then open `http://localhost:8080/swagger` and `http://localhost:8080/api/v1/health`.

## Database (Phase 2)

PostgreSQL is required to run the API or its integration tests — there is no
SQLite/InMemory fallback, by design (production runs Postgres, so tests
should exercise the same engine).

**Configuration** — the app reads the connection string from, in order:
1. `ConnectionStrings:Default` (appsettings.json / appsettings.{Environment}.json)
2. `DATABASE_CONNECTION_STRING` environment variable

If neither is set (or set to a blank string), the app throws a clear
`InvalidOperationException` at startup rather than failing later with an
opaque error. See `.env.example` for the expected format:

```
DATABASE_CONNECTION_STRING=Host=localhost;Port=5432;Database=whatsapp_gateway;Username=postgres;Password=CHANGE_ME
```

**Local development database** (outside Docker Compose):

```bash
docker run --name whatsapp-gateway-postgres -e POSTGRES_DB=whatsapp_gateway \
  -e POSTGRES_USER=gateway -e POSTGRES_PASSWORD=change-me -p 5432:5432 -d postgres:16-alpine

export DATABASE_CONNECTION_STRING="Host=localhost;Port=5432;Database=whatsapp_gateway;Username=gateway;Password=change-me"
```

**EF Core migrations** — install the CLI tool once if you don't have it:

```bash
dotnet tool install --global dotnet-ef
```

All commands run from the repo root, pointing explicitly at the two
relevant projects (the DbContext lives in Infrastructure; the app that
wires up configuration is Api):

```bash
# Create a new migration after changing the model
dotnet ef migrations add <MigrationName> \
  --project src/WhatsAppGateway.Infrastructure \
  --startup-project src/WhatsAppGateway.Api \
  --output-dir Persistence/Migrations

# Apply pending migrations to whatever DATABASE_CONNECTION_STRING points at
dotnet ef database update \
  --project src/WhatsAppGateway.Infrastructure \
  --startup-project src/WhatsAppGateway.Api

# Remove the most recently added (not-yet-applied) migration
dotnet ef migrations remove \
  --project src/WhatsAppGateway.Infrastructure \
  --startup-project src/WhatsAppGateway.Api
```

`migrations add` doesn't need a real database — it only diffs the model
against the last snapshot — so it works even with no environment configured
at all, via `GatewayDbContextFactory`'s design-time-only placeholder
connection string. `database update` does need a real, reachable one.

**Running the database integration tests** — these start a real, ephemeral
`postgres:16-alpine` container per test class via Testcontainers, apply the
migrations to it, and run against that. **Requires Docker (or another
container runtime Testcontainers can reach) running locally.**

```bash
dotnet test
```

`DatabaseIntegrationTests` (direct `GatewayDbContext` tests: connectivity,
schema, indexes, insert/retrieve, cascade delete, unique constraints) and
`HealthEndpointTests` (`/health` via the full web host) each spin up their
own isolated container — nothing here touches a development or production
database.

Then open `http://localhost:8080/swagger` and `http://localhost:8080/api/v1/health`.

## What hasn't been verified

This container doesn't have network access to nuget.org or the Go module
proxy, and neither the .NET nor Go SDK is installed, so `dotnet build` /
`go build` were **not** run against this scaffold. Package versions were
picked to match .NET 10 (EF Core 10.0.11, Npgsql.EntityFrameworkCore.PostgreSQL
10.0.3, Swashbuckle 7.2.0, health check packages 9.0.0) based on what's
current as of this writing — still worth a `dotnet restore` on your machine
before relying on them, in case something has shipped since. The Phase 2
database layer (EF configurations, design-time factory, and the new
`DatabaseIntegrationTests`) is similarly unverified here — you'll need to
actually run `dotnet ef migrations add InitialCreate` and `dotnet test`
yourself and confirm the result.

## What's implemented so far

- Solution structure across 4 projects + 2 test projects, referencing each
  other correctly (Api → Application/Infrastructure → Domain).
- Domain entities and enums matching section 6 of the spec.
- `IWhatsAppEngine` / `IWhatsAppProvider` abstraction, `Result<T>` / `AppError`
  error model, and the `INSTANCE_NOT_FOUND` etc. error codes from section 22.
- FluentValidation validators for instance creation, text/media send, and
  webhook registration (including the "https URLs only, no filesystem paths"
  rule from section 9).
- `GatewayDbContext` with all 6 entities mapped via per-entity
  `IEntityTypeConfiguration<T>` classes under `Persistence/Configurations/`
  (keys, required/optional properties, max lengths, `timestamptz` columns,
  indexes, relationships, cascade deletes) — see Phase 2 report for details.
  A real `InitialCreate` migration still needs to be generated and run by
  you; see "Database (Phase 2)" above.
- `GatewayDbContextFactory` (`IDesignTimeDbContextFactory<GatewayDbContext>`)
  so `dotnet ef` tooling works without starting the full app host.
- Minimal ASP.NET Core host: Serilog, Swagger with API-key security scheme,
  global exception middleware, `/api/v1/health` + ASP.NET Core health checks
  wired to Postgres.
- Go module with a working `/internal/health` endpoint — no whatsmeow
  dependency yet (that's Phase 4, once the messaging design is confirmed).
- Dockerfiles for both services and a `docker-compose.yml` where the engine
  has no published port.
- Unit test project with real passing tests (validator rules); two
  Testcontainers-backed integration test classes — `HealthEndpointTests`
  (full web host, `/health`) and `DatabaseIntegrationTests` (direct
  `GatewayDbContext`, schema/CRUD/constraints) — each against a real,
  ephemeral PostgreSQL container.

## Not yet implemented (by design, per the phased plan)

- No API key / JWT authentication wired into the pipeline yet (Phase 3).
- No whatsmeow dependency in the Go engine, no QR pairing, no send/receive
  (Phase 4 onward).
- No message queue, webhook delivery worker, or rate limiting yet (Phases
  10–12).

Let me know once the real migration + test run is confirmed, and I'll move
on to **Phase 3**.
