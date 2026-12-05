namespace WhatsAppGateway.Infrastructure.Configuration;

// Phase 7 — configurable knobs for WebhookDeliveryWorker (Step 3: "configurable
// polling interval", "configurable batch size").
public class WebhookWorkerOptions
{
    public const string SectionName = "WebhookWorker";

    public int PollIntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 20;

    // How long a claimed-but-not-completed delivery stays locked before
    // another poll can reclaim it (Step 13's recovery path for a worker
    // that crashed/was killed mid-attempt). Comfortably longer than
    // HttpWebhookDeliverySender's own HTTP timeout, so a lease never
    // expires out from under a delivery that's still genuinely in flight.
    public int LockLeaseSeconds { get; set; } = 60;

    // WebhookDeliveryService.RecordAttemptResultAsync's max-attempts cutoff
    // (Step 6 — no infinite retries).
    public int MaxAttempts { get; set; } = 8;
}
