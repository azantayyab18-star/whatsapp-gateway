using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Infrastructure.Persistence;
using WhatsAppGateway.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(RepositoryTestCollection))]
public class AuditLogRepositoryTests : IAsyncLifetime
{
    private readonly PostgresContainerFixture _fixture;
    private GatewayDbContext _context = default!;
    private AuditLogRepository _repository = default!;

    public AuditLogRepositoryTests(PostgresContainerFixture fixture)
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
        _repository = new AuditLogRepository(_context);
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    [Fact]
    public async Task Create_audit_entry()
    {
        var entry = new AuditLog { Action = "instance.created", Actor = "api-key:test" };

        await _repository.AddAsync(Guid.Empty, entry, default);

        var recent = await _repository.GetRecentAsync(Guid.Empty, 10, default);
        recent.Should().Contain(a => a.Id == entry.Id);
    }

    [Fact]
    public async Task GetRecentAsync_orders_most_recent_first()
    {
        var older = new AuditLog { Action = "instance.created", CreatedAt = DateTime.UtcNow.AddMinutes(-10) };
        var newer = new AuditLog { Action = "instance.deleted", CreatedAt = DateTime.UtcNow };
        await _repository.AddAsync(Guid.Empty, older, default);
        await _repository.AddAsync(Guid.Empty, newer, default);

        var recent = await _repository.GetRecentAsync(Guid.Empty, 2, default);

        recent.Select(a => a.Id).Should().Equal(newer.Id, older.Id);
    }

    [Fact]
    public async Task GetRecentAsync_respects_take_limit()
    {
        for (var i = 0; i < 5; i++)
        {
            await _repository.AddAsync(Guid.Empty, new AuditLog { Action = $"action-{i}" }, default);
        }

        var recent = await _repository.GetRecentAsync(Guid.Empty, 3, default);

        recent.Should().HaveCount(3);
    }
}
