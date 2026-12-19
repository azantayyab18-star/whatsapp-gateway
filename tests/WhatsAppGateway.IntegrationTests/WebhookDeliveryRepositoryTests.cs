using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Infrastructure.Persistence;
using WhatsAppGateway.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(RepositoryTestCollection))]
public class WebhookDeliveryRepositoryTests : IAsyncLifetime
{
    private readonly PostgresContainerFixture _fixture;
    private GatewayDbContext _context = default!;
    private WebhookDeliveryRepository _repository = default!;
    private Webhook _webhook = default!;

    public WebhookDeliveryRepositoryTests(PostgresContainerFixture fixture)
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
        _repository = new WebhookDeliveryRepository(_context);

        _webhook = new Webhook
        {
            Url = "https://bimbo.example.com/api/whatsapp/webhook",
            Events = "message.received",
            SecretHash = $"hash-{Guid.NewGuid():N}"
        };
        _context.Webhooks.Add(_webhook);
        await _context.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // WebhookDeliveries is the only table this test class writes to
        // within the shared RepositoryTestCollection database (Webhooks
        // rows accumulate too, but nothing here queries or counts those).
        // GetRetryableAsync is deliberately unscoped by webhook — it's the
        // real retry worker's query, which needs every due delivery across
        // every webhook, not just one — so a row left behind by an earlier
        // test in this class (e.g. GetRetryableAsync_returns_only_undelivered_and_due's
        // "due" delivery, which stays retryable forever once its due-time
        // has passed) would otherwise leak into a later test's result set.
        // Clearing this table after each test removes that leak at its
        // source instead of loosening any assertion to tolerate it.
        await _context.WebhookDeliveries.ExecuteDeleteAsync();
        await _context.DisposeAsync();
    }

    private WebhookDelivery NewDelivery(
        bool success = false, DateTime? nextAttemptAt = null) => new()
    {
        WebhookId = _webhook.Id,
        EventId = $"evt-{Guid.NewGuid():N}",
        EventType = "message.received",
        Payload = "{}",
        Success = success,
        NextAttemptAt = nextAttemptAt
    };

    [Fact]
    public async Task Create_then_retrieve_delivery()
    {
        var delivery = NewDelivery();
        await _repository.AddAsync(Guid.Empty, delivery, default);

        var retrieved = await _repository.GetByIdAsync(Guid.Empty, delivery.Id, default);

        retrieved.Should().NotBeNull();
        retrieved!.EventType.Should().Be("message.received");
    }

    [Fact]
    public async Task GetRetryableAsync_returns_only_undelivered_and_due()
    {
        var now = DateTime.UtcNow;
        var due = NewDelivery(success: false, nextAttemptAt: now.AddMinutes(-1));
        var notYetDue = NewDelivery(success: false, nextAttemptAt: now.AddHours(1));
        var alreadySucceeded = NewDelivery(success: true, nextAttemptAt: now.AddMinutes(-1));
        var neverScheduled = NewDelivery(success: false, nextAttemptAt: null);

        await _repository.AddAsync(Guid.Empty, due, default);
        await _repository.AddAsync(Guid.Empty, notYetDue, default);
        await _repository.AddAsync(Guid.Empty, alreadySucceeded, default);
        await _repository.AddAsync(Guid.Empty, neverScheduled, default);

        var retryable = await _repository.GetRetryableAsync(Guid.Empty, now, 100, default);

        retryable.Select(d => d.Id).Should().Contain(due.Id);
        retryable.Select(d => d.Id).Should().NotContain(notYetDue.Id);
        retryable.Select(d => d.Id).Should().NotContain(alreadySucceeded.Id);
        retryable.Select(d => d.Id).Should().NotContain(neverScheduled.Id);
    }

    [Fact]
    public async Task GetRetryableAsync_orders_earliest_due_first()
    {
        var now = DateTime.UtcNow;
        var soonest = NewDelivery(nextAttemptAt: now.AddMinutes(-30));
        var later = NewDelivery(nextAttemptAt: now.AddMinutes(-5));
        await _repository.AddAsync(Guid.Empty, later, default);
        await _repository.AddAsync(Guid.Empty, soonest, default);

        var retryable = await _repository.GetRetryableAsync(Guid.Empty, now, 100, default);

        retryable.Select(d => d.Id).Should().Equal(soonest.Id, later.Id);
    }

    [Fact]
    public async Task Update_marks_delivery_successful()
    {
        var delivery = NewDelivery(success: false, nextAttemptAt: DateTime.UtcNow);
        await _repository.AddAsync(Guid.Empty, delivery, default);

        delivery.Success = true;
        delivery.DeliveredAt = DateTime.UtcNow;
        delivery.LastHttpStatus = 200;
        await _repository.UpdateAsync(Guid.Empty, delivery, default);

        var retrieved = await _repository.GetByIdAsync(Guid.Empty, delivery.Id, default);
        retrieved!.Success.Should().BeTrue();
        retrieved.LastHttpStatus.Should().Be(200);
    }
}
