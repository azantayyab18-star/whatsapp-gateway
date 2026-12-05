namespace WhatsAppGateway.Application.Interfaces;

// Phase 7, Step 10-12 — turns engine-reported events (IWhatsAppEngine.
// GetPendingEventsAsync) into durable gateway state: persisted messages
// and, from those, WebhookDelivery rows for the background worker to
// deliver. Called on a timer by EngineEventPollingWorker (Infrastructure);
// kept as its own interface (not folded into InstanceService/MessageService)
// because it orchestrates both, plus IWebhookService, for a concern neither
// of those services otherwise has: reacting to engine-originated events
// rather than to an API caller's request.
public interface IEngineEventProcessor
{
    // Processes up to `take` pending engine events in this call and
    // returns how many were successfully processed (for the worker's
    // logging) — a single malformed/unexpected event is logged and
    // skipped rather than aborting the rest of the batch.
    Task<int> ProcessPendingEventsAsync(int take, CancellationToken ct);
}
