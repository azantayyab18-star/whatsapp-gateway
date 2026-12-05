using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using WhatsAppGateway.Infrastructure.Persistence;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// Separate from GatewayApiFactory (Phase 1/2), which deliberately uses a
// non-functional placeholder connection string because HealthEndpointTests
// only hits the static /api/v1/health controller. Phase 5's controllers
// genuinely read/write through EF Core, so this factory boots a real,
// ephemeral Postgres container instead. Same env-var timing fix as
// GatewayApiFactory: Program.cs reads its connection string in top-level
// statements before Build(), so the connection string has to be a real OS
// environment variable set before the host is ever created, not a
// ConfigureWebHost/ConfigureAppConfiguration override (which is merged in
// too late to reach that early read).
//
// Uses EnsureCreatedAsync rather than MigrateAsync: this environment has no
// way to confirm whether a real InitialCreate migration currently exists in
// the working copy this runs against. EnsureCreatedAsync builds the schema
// directly from the current model instead, which is enough to exercise the
// API layer — migration-apply correctness specifically is already covered
// by DatabaseIntegrationTests (Phase 2).
public class ApiTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string ConnectionStringEnvVar = "ConnectionStrings__Default";
    private const string EngineBaseUrlEnvVar = "WhatsAppEngine__BaseUrl";

    // Phase 7 — AesGcmWebhookSecretProtector requires a configured 32-byte
    // key (see WebhookSecurityOptions); WebhooksApiTests/WebhookDeliveriesApiTests
    // exercise WebhookService, which now depends on it. A fixed test-only
    // key (never used outside this factory) rather than leaving it unset —
    // leaving it unset would make every webhook-registration test fail with
    // AesGcmWebhookSecretProtector's fail-fast "no key configured" error,
    // which is correct behavior in production but not what these tests are
    // about.
    private const string WebhookEncryptionKeyEnvVar = "WebhookSecurity__EncryptionKeyBase64";
    private const string TestWebhookEncryptionKeyBase64 = "MDEyMzQ1Njc4OUFCQ0RFRjAxMjM0NTY3ODlBQkNERUY=";

    // Phase 7 — these API tests assert on WebhookDelivery rows directly
    // (pending/retryable counts, Success/NextAttemptAt state), which the
    // real WebhookDeliveryWorker would otherwise race to claim and mutate
    // out from under a running assertion — and it would attempt genuine
    // outbound HTTP calls to whatever fixture URLs the tests register
    // (e.g. https://bimbo.example.com/webhook), which is neither hermetic
    // nor deterministic. WebhookDeliveryWorker/EngineEventPollingWorker get
    // their own focused tests instead (see WebhookDeliveryWorkerTests /
    // EngineEventProcessorTests) rather than running incidentally here.
    private const string BackgroundWorkersEnabledEnvVar = "BackgroundWorkers__Enabled";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine")
        .WithImage("postgres:16-alpine")
        .WithDatabase("whatsapp_gateway_test")
        .WithUsername("gateway_test")
        .WithPassword("gateway_test")
        .Build();

    async Task IAsyncLifetime.InitializeAsync()
    {
        await _postgres.StartAsync();
        Environment.SetEnvironmentVariable(ConnectionStringEnvVar, _postgres.GetConnectionString());

        // The default WhatsAppEngine:BaseUrl (http://whatsapp-engine:8081)
        // only resolves inside Docker Compose. Outside it, that hostname's
        // DNS lookup can take a while to fail, making any test that touches
        // the engine (Connect, SendText, ...) slow rather than reliably
        // fast — 127.0.0.1 with a port nothing listens on refuses the
        // connection immediately instead. No Go engine runs for these API
        // tests; WhatsMeowEngineClient's own failure-translation behavior
        // (always ServiceUnavailable/WhatsAppEngineUnavailable) is what's
        // being exercised here, not a successful engine round-trip — see
        // EngineIntegrationTests for that, against a real running engine.
        Environment.SetEnvironmentVariable(EngineBaseUrlEnvVar, "http://127.0.0.1:1");
        Environment.SetEnvironmentVariable(WebhookEncryptionKeyEnvVar, TestWebhookEncryptionKeyBase64);
        Environment.SetEnvironmentVariable(BackgroundWorkersEnabledEnvVar, "false");

        // Force host creation now (CreateClient does this lazily otherwise)
        // so the schema exists before any test method runs.
        using var scope = Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await context.Database.EnsureCreatedAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        Environment.SetEnvironmentVariable(ConnectionStringEnvVar, null);
        Environment.SetEnvironmentVariable(EngineBaseUrlEnvVar, null);
        Environment.SetEnvironmentVariable(WebhookEncryptionKeyEnvVar, null);
        Environment.SetEnvironmentVariable(BackgroundWorkersEnabledEnvVar, null);
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }
}
