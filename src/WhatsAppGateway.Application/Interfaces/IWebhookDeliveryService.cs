using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

// Did not exist before Phase 4 — Phase 1 defined service interfaces for
// Instance, Message, Webhook, and ApiKey, but not WebhookDelivery. Created
// now, following the exact conventions of the interfaces that do exist
// (Result<T>, CancellationToken, DTOs not domain entities).
public interface IWebhookDeliveryService
{
    Task<Result<WebhookDeliveryDto>> GetAsync(Guid deliveryId, CancellationToken ct);

    // Read path used by the read-only GET /api/v1/webhook-deliveries/retryable
    // endpoint — see IWebhookDeliveryRepository.GetRetryableAsync for the
    // underlying query and its retryability rule (Success == false &&
    // NextAttemptAt due). Phase 7's WebhookDeliveryWorker does NOT use this
    // method to decide what to deliver — it calls
    // IWebhookDeliveryRepository.ClaimDueAsync instead, which applies the
    // same retryability rule plus safe concurrent claiming (this method
    // intentionally does not claim/lock anything, so it stays a safe,
    // side-effect-free read for API callers).
    Task<Result<IReadOnlyList<WebhookDeliveryDto>>> GetRetryableAsync(int take, CancellationToken ct);

    // Business logic for "given this attempt's outcome, what's the
    // delivery's new state" — success marks it delivered (and so it drops
    // out of GetRetryableAsync's results, by that query's existing
    // definition); failure increments AttemptCount and either schedules
    // NextAttemptAt via backoff (transient failure, attempts remaining) or
    // goes terminal (permanent failure, or attempts exhausted — Phase 7,
    // Step 6). The actual HTTP call to the subscriber's webhook URL is
    // WebhookDeliveryWorker's job (Infrastructure), not this method's —
    // this is purely the state-transition logic given that call's outcome.
    Task<Result<WebhookDeliveryDto>> RecordAttemptResultAsync(
        Guid deliveryId, RecordDeliveryAttemptRequest request, CancellationToken ct);
}
