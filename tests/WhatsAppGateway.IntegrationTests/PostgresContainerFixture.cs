using Testcontainers.PostgreSql;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// Shared by database-level integration tests that talk to GatewayDbContext
// directly — no ASP.NET Core host involved. Distinct from GatewayApiFactory,
// which boots the full web app for HTTP-level tests (/health). Each test
// class using this fixture gets its own fresh container and therefore its
// own fresh, isolated database — nothing here touches development or
// production data. Requires Docker, same as GatewayApiFactory.
public class PostgresContainerFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder("postgres:16-alpine")
        .WithImage("postgres:16-alpine")
        .WithDatabase("whatsapp_gateway_test")
        .WithUsername("gateway_test")
        .WithPassword("gateway_test")
        .Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}
