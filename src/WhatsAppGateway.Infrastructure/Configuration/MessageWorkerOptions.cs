namespace WhatsAppGateway.Infrastructure.Configuration;

// Phase 8 — configurable knobs for MessageProcessingWorker, mirroring
// WebhookWorkerOptions' shape exactly.
public class MessageWorkerOptions
{
    public const string SectionName = "MessageWorker";

    public int PollIntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 20;
    public int PendingRecoveryMinutes { get; set; } = 5;

    // How long a claimed-but-not-completed message stays locked before
    // another poll can reclaim it (Step 6/7 — recovery for a worker that
    // crashed/was killed mid-retry). Comfortably longer than a single
    // engine call is expected to take.
    public int LockLeaseSeconds { get; set; } = 60;

    // MessageService.ApplySendResultAsync's max-attempts cutoff (Step 4 —
    // no infinite retries). The first, synchronous attempt inside
    // SendTextAsync/SendMediaAsync counts as attempt 1; this bounds how
    // many additional retries MessageProcessingWorker will make beyond
    // that.
    public int MaxAttempts { get; set; } = 5;
}
