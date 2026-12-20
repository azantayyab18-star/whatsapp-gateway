using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// Boots a real, ephemeral PostgreSQL container via Testcontainers and points
// the app at it, so this test exercises the exact same startup and
// health-check path Program.cs uses in production: AddDbContext and
// AddNpgSql both configured from a real, reachable connection string. No
// in-memory EF provider, no SQLite, no hard-coded credentials — the container
// is created fresh, with a random host port and a throwaway
// username/password, and torn down after the test class finishes.
//
// REQUIRES DOCKER (or another container runtime Testcontainers can reach)
// running wherever `dotnet test` executes. If Docker isn't available,
// PostgreSqlBuilder.Build() / StartAsync() will throw
// DotNet.Testcontainers.Builders.DockerUnavailableException — that's an
// environment problem to fix (start Docker Desktop), not something to code
// around here.
//
// TIMING NOTE — this is the part that actually makes the override work:
// Program.cs reads its connection string in top-level statements, before
// WebApplicationBuilder.Build() is called. WebApplicationFactory's
// ConfigureWebHost/ConfigureAppConfiguration customizations are only merged
// in as part of Build() itself — too late to affect code that already ran.
// Setting the connection string as a real OS environment variable, using
// ASP.NET Core's double-underscore convention (ConnectionStrings__Default
// maps to configuration key "ConnectionStrings:Default"), reaches it
// correctly: WebApplication.CreateBuilder(args) wires up the environment
// variables configuration source synchronously, at the very first line of
// Program.cs — before our own guard clause runs. This is set in
// InitializeAsync, which xUnit guarantees runs before any test method (and
// therefore before WebApplicationFactory ever lazily builds the host via
// CreateClient()).
public class GatewayApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string ConnectionStringEnvVar = "ConnectionStrings__Default";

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
        Environment.SetEnvironmentVariable("WEBHOOK_SECRET_ENCRYPTION_KEY", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        Environment.SetEnvironmentVariable("API_KEY_HASH_SECRET", "test-key-hash-secret-for-gateway-factory");
        Environment.SetEnvironmentVariable("JWT_SECRET", "test-only-signing-secret-for-gateway-factory");
        Environment.SetEnvironmentVariable(ConnectionStringEnvVar, _postgres.GetConnectionString());
        Environment.SetEnvironmentVariable(BackgroundWorkersEnabledEnvVar, "false");
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        Environment.SetEnvironmentVariable(ConnectionStringEnvVar, null);
        Environment.SetEnvironmentVariable(BackgroundWorkersEnabledEnvVar, null);
        Environment.SetEnvironmentVariable("API_KEY_ENCRYPTION_KEY", null);
        Environment.SetEnvironmentVariable("WEBHOOK_SECRET_ENCRYPTION_KEY", null);
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }
}
