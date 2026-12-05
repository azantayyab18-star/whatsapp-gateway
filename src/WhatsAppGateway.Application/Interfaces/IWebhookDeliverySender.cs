using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

// Phase 7, Step 5 — the actual HTTP call to a subscriber's webhook URL.
// Kept as its own abstraction (not inlined into the worker) so
// signing/timeout/retry-classification logic has one independently
// unit-testable home, matching IWhatsAppEngine's existing precedent of
// never doing raw HTTP calls inline in Application/worker code. Implemented
// in Infrastructure (HttpWebhookDeliverySender) with its own typed
// HttpClient, timeout, and CancellationToken support (Step 5).
public interface IWebhookDeliverySender
{
    Task<WebhookDeliveryAttemptResult> SendAsync(
        string url, string secret, string eventId, string eventType, string payloadJson, CancellationToken ct);
}
