using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Infrastructure.Persistence;
using WhatsAppGateway.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(RepositoryTestCollection))]
public class WebhookRepositoryTests : IAsyncLifetime
{
    private readonly PostgresContainerFixture _fixture;
    private GatewayDbContext _context = default!;
    private WebhookRepository _repository = default!;

    public WebhookRepositoryTests(PostgresContainerFixture fixture)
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
        _repository = new WebhookRepository(_context);
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private static Webhook NewWebhook(bool isActive = true) => new()
    {
        Url = "https://bimbo.example.com/api/whatsapp/webhook",
        Events = "message.received,message.delivered",
        SecretHash = $"hash-{Guid.NewGuid():N}",
        IsActive = isActive
    };

    [Fact]
    public async Task Create_then_retrieve_webhook()
    {
        var webhook = NewWebhook();
        await _repository.AddAsync(Guid.Empty, webhook, default);

        var retrieved = await _repository.GetByIdAsync(Guid.Empty, webhook.Id, default);

        retrieved.Should().NotBeNull();
        retrieved!.Url.Should().Be(webhook.Url);
    }

    [Fact]
    public async Task GetActiveAsync_returns_only_active_webhooks()
    {
        var active = NewWebhook(isActive: true);
        var inactive = NewWebhook(isActive: false);
        await _repository.AddAsync(Guid.Empty, active, default);
        await _repository.AddAsync(Guid.Empty, inactive, default);

        var result = await _repository.GetActiveAsync(Guid.Empty, default);

        result.Should().Contain(w => w.Id == active.Id);
        result.Should().NotContain(w => w.Id == inactive.Id);
    }

    [Fact]
    public async Task Update_persists_changes()
    {
        var webhook = NewWebhook(isActive: true);
        await _repository.AddAsync(Guid.Empty, webhook, default);

        webhook.IsActive = false;
        await _repository.UpdateAsync(Guid.Empty, webhook, default);

        var retrieved = await _repository.GetByIdAsync(Guid.Empty, webhook.Id, default);
        retrieved!.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Delete_removes_the_webhook()
    {
        var webhook = NewWebhook();
        await _repository.AddAsync(Guid.Empty, webhook, default);

        var deleted = await _repository.DeleteAsync(Guid.Empty, webhook.Id, default);

        deleted.Should().BeTrue();
        (await _repository.GetByIdAsync(Guid.Empty, webhook.Id, default)).Should().BeNull();
    }
}
