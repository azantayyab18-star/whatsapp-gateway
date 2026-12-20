using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using WhatsAppGateway.Infrastructure.Persistence;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

public class ApiTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string ConnectionStringEnvVar = "ConnectionStrings__Default";
    private const string EngineBaseUrlEnvVar = "WhatsAppEngine__BaseUrl";

    private const string WebhookEncryptionKeyEnvVar = "WebhookSecurity__EncryptionKeyBase64";
    private const string TestWebhookEncryptionKeyBase64 = "MDEyMzQ1Njc4OUFCQ0RFRjAxMjM0NTY3ODlBQkNERUY=";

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
        Environment.SetEnvironmentVariable("API_KEY_ENCRYPTION_KEY", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        Environment.SetEnvironmentVariable("API_KEY_HASH_SECRET", "test-key-hash-secret-for-gateway-factory");
        Environment.SetEnvironmentVariable("JWT_SECRET", "test-only-signing-secret-for-gateway-factory");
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
        await context.Database.MigrateAsync();
        await context.Users.Where(u => u.Id == Guid.Empty)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.MaxInstances, 100));
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        Environment.SetEnvironmentVariable(ConnectionStringEnvVar, null);
        Environment.SetEnvironmentVariable(EngineBaseUrlEnvVar, null);
        Environment.SetEnvironmentVariable(WebhookEncryptionKeyEnvVar, null);
        Environment.SetEnvironmentVariable(BackgroundWorkersEnabledEnvVar, null);
        Environment.SetEnvironmentVariable("API_KEY_ENCRYPTION_KEY", null);
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }
}
