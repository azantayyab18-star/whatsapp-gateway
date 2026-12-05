using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Repositories;

public interface IWebhookDeliveryRepository
{
    Task<WebhookDelivery?> GetByIdAsync(Guid id, CancellationToken ct);

    // Undelivered (Success == false) deliveries whose next attempt is due
    // (NextAttemptAt <= asOfUtc), ordered oldest-due-first, bounded by take.
    // Matches the existing (Success, NextAttemptAt) index. The domain has no
    // separate Status enum on this entity — Success + NextAttemptAt are the
    // fields that actually drive retry logic (see Phase 2 report). Read-only
    // — does NOT claim/lock rows; used by the read-only API
    // (GET /api/v1/webhook-deliveries/retryable). The worker uses
    // ClaimDueAsync instead, which is the same retryability rule plus safe
    // concurrent claiming.
    Task<IReadOnlyList<WebhookDelivery>> GetRetryableAsync(DateTime asOfUtc, int take, CancellationToken ct);

    // Phase 7 — atomically claims up to `take` due, unclaimed (or
    // stale-claimed) deliveries for this worker and returns them, in one
    // short server-side transaction (a single UPDATE ... FROM (SELECT ...
    // FOR UPDATE SKIP LOCKED) statement). "Stale-claimed" means LockedAt is
    // older than `staleAfter` — a previous claim whose worker crashed or
    // was killed before recording an outcome; this is the recovery path
    // for jobs claimed-but-not-completed (Step 13), not a separate
    // "requeue" operation. Never leaves a claimed row locked forever: the
    // worker must call ReleaseClaimAsync/UpdateAsync (which clears
    // LockedAt/LockedBy) once it has an outcome, and any claim it never
    // gets to simply expires after `staleAfter` for the next poll to pick
    // up. Safe to call from multiple worker processes concurrently — FOR
    // UPDATE SKIP LOCKED guarantees no two callers ever claim the same row.
    Task<IReadOnlyList<WebhookDelivery>> ClaimDueAsync(
        DateTime asOfUtc, int take, string workerId, TimeSpan staleAfter, CancellationToken ct);

    Task AddAsync(WebhookDelivery delivery, CancellationToken ct);
    Task UpdateAsync(WebhookDelivery delivery, CancellationToken ct);
}
