using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;
using WhatsAppGateway.Infrastructure.Persistence;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// Exercises GatewayDbContext directly against a real, ephemeral PostgreSQL
// container (via PostgresContainerFixture) — proving the EF Core model and
// the InitialCreate migration actually work against Postgres, not just that
// they compile. No mocked DbContext, no SQLite/EF InMemory substitute.
//
// Flow per test: container already running (started once for the class by
// the fixture) -> fresh GatewayDbContext -> Database.MigrateAsync() applies
// InitialCreate to this container's clean database -> the test's own
// operation -> context disposed. A fresh DbContext per test method is
// standard xUnit isolation (a new test class instance per [Fact]); the
// underlying container and database persist across the whole class.
public class DatabaseIntegrationTests : IClassFixture<PostgresContainerFixture>, IAsyncLifetime
{
    private readonly PostgresContainerFixture _fixture;
    private GatewayDbContext _context = default!;

    public DatabaseIntegrationTests(PostgresContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseNpgsql(_fixture.Container.GetConnectionString())
            .Options;

        _context = new GatewayDbContext(options);

        await _context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
    }

    [Fact]
    public async Task Can_connect_to_postgres()
    {
        var canConnect = await _context.Database.CanConnectAsync();
        canConnect.Should().BeTrue();
    }

    [Fact]
    public async Task Can_execute_a_basic_query()
    {
        // The point isn't the count value — it's that a real query round-trips
        // to Postgres and back through EF Core without error.
        var count = await _context.Instances.CountAsync();
        count.Should().BeGreaterOrEqualTo(0);
    }

    [Fact]
    public async Task Migration_creates_expected_tables()
    {
        var connection = _context.Database.GetDbConnection();
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'";

        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        tables.Should().Contain(new[]
        {
            "Instances", "Messages", "Webhooks", "WebhookDeliveries", "ApiKeys", "AuditLogs"
        });
    }

    [Fact]
    public async Task Migration_creates_expected_indexes()
    {
        var connection = _context.Database.GetDbConnection();
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT indexname FROM pg_indexes WHERE schemaname = 'public'";

        var indexes = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            indexes.Add(reader.GetString(0));
        }

        // Exact generated names depend on EF Core's naming convention, so
        // this checks the ones we can name with confidence rather than an
        // exhaustive list of every index.
        indexes.Should().Contain(i => i.Contains("Instances") && i.Contains("Name"));
        indexes.Should().Contain(i => i.Contains("Messages") && i.Contains("InstanceId"));
    }

    [Fact]
    public async Task Can_insert_and_retrieve_an_instance()
    {
        var instance = new Instance { Name = $"test-{Guid.NewGuid():N}" };

        _context.Instances.Add(instance);
        await _context.SaveChangesAsync();

        var retrieved = await _context.Instances.FindAsync(instance.Id);

        retrieved.Should().NotBeNull();
        retrieved!.Name.Should().Be(instance.Name);
        retrieved.Status.Should().Be(InstanceStatus.Created);
    }

    [Fact]
    public async Task Cascade_delete_removes_messages_when_instance_is_deleted()
    {
        var instance = new Instance { Name = $"test-{Guid.NewGuid():N}" };
        _context.Instances.Add(instance);
        await _context.SaveChangesAsync();

        var message = new Message
        {
            InstanceId = instance.Id,
            RemoteJid = "923001234567@s.whatsapp.net",
            MessageType = MessageType.Text,
            Direction = MessageDirection.Outbound,
            Body = "Your Bimbo order has been confirmed."
        };
        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        _context.Instances.Remove(instance);
        await _context.SaveChangesAsync();

        var remaining = await _context.Messages.FindAsync(message.Id);
        remaining.Should().BeNull();
    }

    [Fact]
    public async Task Duplicate_instance_name_violates_unique_constraint()
    {
        var name = $"test-{Guid.NewGuid():N}";
        _context.Instances.Add(new Instance { Name = name });
        await _context.SaveChangesAsync();

        _context.Instances.Add(new Instance { Name = name });

        var act = async () => await _context.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
    }
}
