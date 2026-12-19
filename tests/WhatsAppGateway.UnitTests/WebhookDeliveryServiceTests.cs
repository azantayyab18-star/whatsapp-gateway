using FluentAssertions;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Domain.Entities;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class WebhookDeliveryServiceTests
{
    private readonly Mock<IWebhookDeliveryRepository> _repository = new();
    private readonly WebhookDeliveryService _service;

    public WebhookDeliveryServiceTests()
    {
        _service = new WebhookDeliveryService(_repository.Object);
    }

    [Fact]
    public async Task GetAsync_returns_not_found_for_a_missing_delivery()
    {
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WebhookDelivery?)null);

        var result = await _service.GetAsync(Guid.Empty, Guid.NewGuid(), default);

        result.Error!.Code.Should().Be(ErrorCodes.WebhookDeliveryNotFound);
    }

    [Fact]
    public async Task GetRetryableAsync_maps_repository_results_to_dtos()
    {
        _repository.Setup(r => r.GetRetryableAsync(Guid.Empty, It.IsAny<DateTime>(), 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<WebhookDelivery> { new() { WebhookId = Guid.NewGuid(), EventId = "e1", EventType = "message.received", Payload = "{}" } });

        var result = await _service.GetRetryableAsync(Guid.Empty, 50, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().ContainSingle(d => d.EventId == "e1");
    }

    [Fact]
    public async Task RecordAttemptResultAsync_success_clears_retry_schedule()
    {
        var delivery = new WebhookDelivery { WebhookId = Guid.NewGuid(), EventId = "e1", EventType = "x", Payload = "{}", NextAttemptAt = DateTime.UtcNow };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, delivery.Id, It.IsAny<CancellationToken>())).ReturnsAsync(delivery);

        var result = await _service.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id, new RecordDeliveryAttemptRequest(true, 200, null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Success.Should().BeTrue();
        result.Value.NextAttemptAt.Should().BeNull();
        result.Value.DeliveredAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RecordAttemptResultAsync_failure_schedules_a_future_retry_and_increments_attempt_count()
    {
        var delivery = new WebhookDelivery { WebhookId = Guid.NewGuid(), EventId = "e1", EventType = "x", Payload = "{}", AttemptCount = 0 };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, delivery.Id, It.IsAny<CancellationToken>())).ReturnsAsync(delivery);

        var result = await _service.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id, new RecordDeliveryAttemptRequest(false, 500, "timeout"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Success.Should().BeFalse();
        result.Value.AttemptCount.Should().Be(1);
        result.Value.NextAttemptAt.Should().NotBeNull();
        result.Value.NextAttemptAt.Should().BeAfter(DateTime.UtcNow); // still due in the future, not immediately retryable
    }

    [Fact]
    public async Task RecordAttemptResultAsync_returns_not_found_for_a_missing_delivery()
    {
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WebhookDelivery?)null);

        var result = await _service.RecordAttemptResultAsync(Guid.Empty,
            Guid.NewGuid(), new RecordDeliveryAttemptRequest(true, 200, null), default);

        result.Error!.Code.Should().Be(ErrorCodes.WebhookDeliveryNotFound);
    }

    // --- Phase 7: terminal failure (Step 6 — no infinite retries) ---

    [Fact]
    public async Task RecordAttemptResultAsync_a_non_transient_failure_goes_terminal_immediately()
    {
        // A 4xx the subscriber returned deliberately (bad signature check,
        // malformed body) — resending the identical payload won't change
        // the outcome, so this must not wait out the normal backoff
        // schedule before giving up.
        var delivery = new WebhookDelivery { WebhookId = Guid.NewGuid(), EventId = "e1", EventType = "x", Payload = "{}", AttemptCount = 0 };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, delivery.Id, It.IsAny<CancellationToken>())).ReturnsAsync(delivery);

        var result = await _service.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id, new RecordDeliveryAttemptRequest(false, 401, "unauthorized", IsTransient: false), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Success.Should().BeFalse();
        result.Value.AttemptCount.Should().Be(1);
        result.Value.NextAttemptAt.Should().BeNull("a permanent failure must not schedule another attempt");
    }

    [Fact]
    public async Task RecordAttemptResultAsync_a_transient_failure_keeps_retrying_until_max_attempts()
    {
        var delivery = new WebhookDelivery
        {
            WebhookId = Guid.NewGuid(), EventId = "e1", EventType = "x", Payload = "{}", AttemptCount = 0
        };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, delivery.Id, It.IsAny<CancellationToken>())).ReturnsAsync(delivery);

        var service = new WebhookDeliveryService(_repository.Object, maxAttempts: 3);

        for (var attempt = 1; attempt < 3; attempt++)
        {
            var result = await service.RecordAttemptResultAsync(Guid.Empty,
                delivery.Id, new RecordDeliveryAttemptRequest(false, 503, "unavailable"), default);
            result.Value!.NextAttemptAt.Should().NotBeNull($"attempt {attempt} of 3 should still be retryable");
        }

        // The 3rd (== maxAttempts) transient failure must now go terminal —
        // no infinite retry even though every individual failure was itself
        // transient/retryable in isolation.
        var finalResult = await service.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id, new RecordDeliveryAttemptRequest(false, 503, "unavailable"), default);

        finalResult.Value!.AttemptCount.Should().Be(3);
        finalResult.Value.NextAttemptAt.Should().BeNull("max attempts reached — this must be the terminal failure");
    }

    [Fact]
    public async Task RecordAttemptResultAsync_clears_the_processing_lease_on_every_outcome()
    {
        // Whatever the outcome, the claim taken by ClaimDueAsync must never
        // be left locked (Step 13) — this is what actually releases it.
        var delivery = new WebhookDelivery
        {
            WebhookId = Guid.NewGuid(), EventId = "e1", EventType = "x", Payload = "{}",
            LockedAt = DateTime.UtcNow, LockedBy = "worker-1"
        };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, delivery.Id, It.IsAny<CancellationToken>())).ReturnsAsync(delivery);

        await _service.RecordAttemptResultAsync(Guid.Empty,
            delivery.Id, new RecordDeliveryAttemptRequest(false, 500, "boom"), default);

        delivery.LockedAt.Should().BeNull();
        delivery.LockedBy.Should().BeNull();
    }
}
