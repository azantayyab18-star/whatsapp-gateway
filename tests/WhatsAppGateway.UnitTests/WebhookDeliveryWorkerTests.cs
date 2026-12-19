using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Infrastructure.BackgroundServices;
using WhatsAppGateway.Infrastructure.Configuration;
using Xunit;

namespace WhatsAppGateway.UnitTests;

// Phase 7, Steps 3-6 — exercises WebhookDeliveryWorker's one poll cycle
// (ProcessDueDeliveriesAsync is private, so these go through the public
// ExecuteAsync/StartAsync surface a hosted service actually exposes) using
// a real minimal DI container with mocked leaf services registered in it —
// this is simpler and more representative than hand-mocking
// IServiceScopeFactory/IServiceScope, and exercises the worker's actual
// "create a scope, resolve from it" code path rather than a mocked stand-in
// for that behavior.
public class WebhookDeliveryWorkerTests
{
    private static (WebhookDeliveryWorker Worker, Mock<IWebhookDeliveryRepository> Deliveries,
        Mock<IWebhookRepository> Webhooks, Mock<IWebhookDeliveryService> DeliveryService,
        Mock<IWebhookDeliverySender> Sender, Mock<IWebhookSecretProtector> SecretProtector)
        Build(WebhookWorkerOptions? options = null)
    {
        var deliveries = new Mock<IWebhookDeliveryRepository>();
        var webhooks = new Mock<IWebhookRepository>();
        var deliveryService = new Mock<IWebhookDeliveryService>();
        var sender = new Mock<IWebhookDeliverySender>();
        var secretProtector = new Mock<IWebhookSecretProtector>();

        var services = new ServiceCollection();
        services.AddSingleton(deliveries.Object);
        services.AddSingleton(webhooks.Object);
        services.AddSingleton(deliveryService.Object);
        services.AddSingleton(sender.Object);
        services.AddSingleton(secretProtector.Object);
        var provider = services.BuildServiceProvider();

        var worker = new WebhookDeliveryWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options ?? new WebhookWorkerOptions { PollIntervalSeconds = 1, BatchSize = 10, LockLeaseSeconds = 60 }),
            new WorkerHeartbeat(),
            NullLogger<WebhookDeliveryWorker>.Instance);

        return (worker, deliveries, webhooks, deliveryService, sender, secretProtector);
    }

    // Runs the worker for just long enough to guarantee at least one poll
    // tick has completed, then stops it — PeriodicTimer's first tick fires
    // only after the interval elapses, so PollIntervalSeconds is set to 1
    // in Build() and this waits comfortably longer than that.
    private static async Task RunOnePollAsync(WebhookDeliveryWorker worker)
    {
        using var cts = new CancellationTokenSource();
        var runTask = worker.StartAsync(cts.Token);
        await Task.Delay(TimeSpan.FromSeconds(2));
        cts.Cancel();
        await worker.StopAsync(CancellationToken.None);
        await runTask;
    }

    [Fact]
    public async Task ExecuteAsync_when_nothing_is_due_it_never_touches_the_other_services()
    {
        var (worker, deliveries, webhooks, deliveryService, sender, secretProtector) = Build();
        deliveries.Setup(d => d.ClaimDueAsync(
                It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<WebhookDelivery>());

        await RunOnePollAsync(worker);

        // The lazy-resolution behavior this asserts is what keeps an idle
        // poll (the common case) from ever needing a configured webhook
        // secret encryption key — see WebhookDeliveryWorker's
        // ProcessDueDeliveriesAsync doc comment.
        webhooks.Verify(w => w.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        deliveryService.Verify(s => s.RecordAttemptResultAsync(Guid.Empty,
            It.IsAny<Guid>(), It.IsAny<RecordDeliveryAttemptRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        sender.Verify(s => s.SendAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_delivers_a_claimed_item_and_records_the_successful_outcome()
    {
        var (worker, deliveries, webhooks, deliveryService, sender, secretProtector) = Build();

        var webhook = new Webhook { Url = "https://example.test/hook", SecretHash = "ciphertext", IsActive = true };
        var delivery = new WebhookDelivery
        {
            WebhookId = webhook.Id, EventId = "evt-1", EventType = "message.received", Payload = "{\"a\":1}"
        };

        deliveries.SetupSequence(d => d.ClaimDueAsync(
                It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<WebhookDelivery> { delivery })
            .ReturnsAsync(new List<WebhookDelivery>());
        webhooks.Setup(w => w.GetByIdAsync(Guid.Empty, webhook.Id, It.IsAny<CancellationToken>())).ReturnsAsync(webhook);
        secretProtector.Setup(p => p.Unprotect("ciphertext")).Returns("plaintext-secret");
        sender.Setup(s => s.SendAsync(
                webhook.Url, "plaintext-secret", delivery.EventId, delivery.EventType, delivery.Payload, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WebhookDeliveryAttemptResult(true, IsTransient: false, 200, null));
        deliveryService.Setup(s => s.RecordAttemptResultAsync(Guid.Empty,
                delivery.Id, It.IsAny<RecordDeliveryAttemptRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<WebhookDeliveryDto>.Success(
                new WebhookDeliveryDto(delivery.Id, webhook.Id, delivery.EventId, delivery.EventType, 1, true, 200, null, delivery.CreatedAt, null, DateTime.UtcNow)));

        await RunOnePollAsync(worker);

        deliveryService.Verify(s => s.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id,
            It.Is<RecordDeliveryAttemptRequest>(r => r.Success && r.HttpStatus == 200),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_a_delivery_whose_webhook_was_deactivated_is_recorded_as_a_permanent_failure()
    {
        var (worker, deliveries, webhooks, deliveryService, sender, _) = Build();

        var delivery = new WebhookDelivery { WebhookId = Guid.NewGuid(), EventId = "evt-1", EventType = "x", Payload = "{}" };
        deliveries.SetupSequence(d => d.ClaimDueAsync(
                It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<WebhookDelivery> { delivery })
            .ReturnsAsync(new List<WebhookDelivery>());
        webhooks.Setup(w => w.GetByIdAsync(Guid.Empty, delivery.WebhookId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Webhook?)null);
        deliveryService.Setup(s => s.RecordAttemptResultAsync(Guid.Empty,
                delivery.Id, It.IsAny<RecordDeliveryAttemptRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<WebhookDeliveryDto>.Success(
                new WebhookDeliveryDto(delivery.Id, delivery.WebhookId, delivery.EventId, delivery.EventType, 1, false, null, "gone", delivery.CreatedAt, null, null)));

        await RunOnePollAsync(worker);

        deliveryService.Verify(s => s.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id,
            It.Is<RecordDeliveryAttemptRequest>(r => !r.Success && !r.IsTransient),
            It.IsAny<CancellationToken>()), Times.Once);
        sender.Verify(s => s.SendAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_an_unexpected_exception_from_the_sender_does_not_crash_the_worker()
    {
        var (worker, deliveries, webhooks, deliveryService, sender, secretProtector) = Build();

        var webhook = new Webhook { Url = "https://example.test/hook", SecretHash = "ciphertext", IsActive = true };
        var delivery = new WebhookDelivery { WebhookId = webhook.Id, EventId = "evt-1", EventType = "x", Payload = "{}" };

        deliveries.SetupSequence(d => d.ClaimDueAsync(
                It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<WebhookDelivery> { delivery })
            .ReturnsAsync(new List<WebhookDelivery>());
        webhooks.Setup(w => w.GetByIdAsync(Guid.Empty, webhook.Id, It.IsAny<CancellationToken>())).ReturnsAsync(webhook);
        secretProtector.Setup(p => p.Unprotect("ciphertext")).Returns("plaintext-secret");
        sender.Setup(s => s.SendAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        deliveryService.Setup(s => s.RecordAttemptResultAsync(Guid.Empty,
                delivery.Id, It.IsAny<RecordDeliveryAttemptRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<WebhookDeliveryDto>.Success(
                new WebhookDeliveryDto(delivery.Id, webhook.Id, delivery.EventId, delivery.EventType, 1, false, null, "err", delivery.CreatedAt, DateTime.UtcNow.AddMinutes(1), null)));

        // Must not throw out of ExecuteAsync/StartAsync — a single bad job
        // must not kill the worker (Step 3).
        var act = async () => await RunOnePollAsync(worker);
        await act.Should().NotThrowAsync();

        deliveryService.Verify(s => s.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id,
            It.Is<RecordDeliveryAttemptRequest>(r => !r.Success && r.IsTransient),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
