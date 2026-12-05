using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Services;

public class WebhookDeliveryService : IWebhookDeliveryService
{
    // Backoff constants: not derived from anywhere else in the codebase —
    // flagged in the Phase 4 report as needing approval, same as any other
    // genuinely new numeric business rule. Standard doubling backoff,
    // capped so a long-failing delivery doesn't drift to absurd delays.
    private static readonly TimeSpan BaseDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);

    // Phase 7 — Step 6 requires a maximum attempt count; unbounded retry
    // was the one genuine gap in the Phase 4 backoff logic. Defaults to 8
    // (roughly 30s, 1m, 2m, 4m, 8m, 16m, 32m, capped 1h — about 2 hours of
    // total retry window), configurable via the constructor for the
    // worker's DI registration (see WebhookWorkerOptions.MaxAttempts in
    // Program.cs); defaulted here too so existing callers/tests that
    // construct this service with just a repository keep working unchanged.
    private readonly int _maxAttempts;
    private readonly IWebhookDeliveryRepository _deliveries;

    public WebhookDeliveryService(IWebhookDeliveryRepository deliveries, int maxAttempts = 8)
    {
        _deliveries = deliveries;
        _maxAttempts = maxAttempts;
    }

    public async Task<Result<WebhookDeliveryDto>> GetAsync(Guid deliveryId, CancellationToken ct)
    {
        var delivery = await _deliveries.GetByIdAsync(deliveryId, ct);
        return delivery is null
            ? AppError.NotFound(ErrorCodes.WebhookDeliveryNotFound, $"Webhook delivery '{deliveryId}' was not found.")
            : Result<WebhookDeliveryDto>.Success(ToDto(delivery));
    }

    public async Task<Result<IReadOnlyList<WebhookDeliveryDto>>> GetRetryableAsync(int take, CancellationToken ct)
    {
        var retryable = await _deliveries.GetRetryableAsync(DateTime.UtcNow, take, ct);
        return Result<IReadOnlyList<WebhookDeliveryDto>>.Success(retryable.Select(ToDto).ToList());
    }

    public async Task<Result<WebhookDeliveryDto>> RecordAttemptResultAsync(
        Guid deliveryId, RecordDeliveryAttemptRequest request, CancellationToken ct)
    {
        var delivery = await _deliveries.GetByIdAsync(deliveryId, ct);
        if (delivery is null)
        {
            return AppError.NotFound(ErrorCodes.WebhookDeliveryNotFound, $"Webhook delivery '{deliveryId}' was not found.");
        }

        delivery.AttemptCount++;
        delivery.LastHttpStatus = request.HttpStatus;
        delivery.LastError = request.ErrorMessage;
        delivery.Success = request.Success;

        // Phase 7 — the worker's processing lease (see ClaimDueAsync) ends
        // once an outcome is recorded, success or failure alike. Clearing
        // it here (rather than requiring a separate call) means a caller
        // can never record a result and accidentally leave the row locked.
        delivery.LockedAt = null;
        delivery.LockedBy = null;

        if (request.Success)
        {
            delivery.DeliveredAt = DateTime.UtcNow;
            delivery.NextAttemptAt = null;
        }
        else if (!request.IsTransient || delivery.AttemptCount >= _maxAttempts)
        {
            // Terminal failure (Step 6) — two ways to get here: (a) the
            // failure itself is permanent (e.g. HTTP 400/401/404 — the
            // subscriber rejected the request; retrying identical bytes
            // won't change that), or (b) it's transient but AttemptCount
            // has exhausted _maxAttempts. No Status enum exists on this
            // entity to hold a distinct "Failed" state (see the Phase 2
            // design note on WebhookDeliveryConfiguration), so terminal
            // failure is expressed the same way GetRetryableAsync already
            // reads retryability — NextAttemptAt = null. Combined with
            // Success == false, that's unambiguous: null+false is terminal,
            // null+true is delivered, non-null+false is still pending a
            // future attempt. No infinite retry either way: this
            // permanently stops matching GetRetryableAsync/ClaimDueAsync's
            // "NextAttemptAt IS NOT NULL" filter.
            delivery.NextAttemptAt = null;
        }
        else
        {
            // Doubling backoff from AttemptCount, capped at MaxDelay. Once
            // Success stays false and NextAttemptAt is set to a due time,
            // this delivery satisfies GetRetryableAsync's existing filter
            // again automatically — no separate "re-enqueue" step needed.
            var backoff = TimeSpan.FromSeconds(
                Math.Min(BaseDelay.TotalSeconds * Math.Pow(2, delivery.AttemptCount - 1), MaxDelay.TotalSeconds));
            delivery.NextAttemptAt = DateTime.UtcNow.Add(backoff);
        }

        await _deliveries.UpdateAsync(delivery, ct);
        return Result<WebhookDeliveryDto>.Success(ToDto(delivery));
    }

    private static WebhookDeliveryDto ToDto(WebhookDelivery d) => new(
        d.Id, d.WebhookId, d.EventId, d.EventType, d.AttemptCount, d.Success,
        d.LastHttpStatus, d.LastError, d.CreatedAt, d.NextAttemptAt, d.DeliveredAt);
}
