using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Application.Repositories;

public interface IMessageRepository
{
    Task<Message?> GetByIdAsync(Guid id, CancellationToken ct);

    // Matching inbound delivery/read-status events back to the Message they
    // belong to (see the filtered index on ExternalMessageId).
    Task<Message?> GetByExternalMessageIdAsync(string externalMessageId, CancellationToken ct);

    // Phase 8, Step 2 — idempotent-replay lookup: finds a previously
    // persisted message for this exact (InstanceId, ClientMessageId) pair,
    // if one exists. Read-only fast path only — the actual race-safety
    // guarantee comes from the database's unique constraint (see
    // MessageConfiguration), not from this check; MessageService also
    // catches the constraint violation directly for the case where two
    // requests race past this check at the same time.
    Task<Message?> GetByClientMessageIdAsync(Guid instanceId, string clientMessageId, CancellationToken ct);

    // Paginated, most-recent-first — matches the existing (InstanceId,
    // CreatedAt) composite index. skip/take keep this from ever loading an
    // entire instance's message history at once.
    Task<IReadOnlyList<Message>> GetByInstanceAsync(Guid instanceId, int skip, int take, CancellationToken ct);

    // Queue-style read: oldest-first (FIFO), bounded by take, filtered
    // server-side by status — never loads the whole table. Matches the
    // composite (Status, NextAttemptAt, LockedAt) index. Read-only, not a
    // claim — see ClaimDueForRetryAsync for the worker's actual safe-claim
    // read.
    Task<IReadOnlyList<Message>> GetByStatusAsync(MessageStatus status, int take, CancellationToken ct);

    // Phase 8, Step 3/4/6 — atomically claims up to `take` due Queued
    // messages for this worker and returns them, in one short server-side
    // transaction (a single UPDATE ... FROM (SELECT ... FOR UPDATE SKIP
    // LOCKED) statement) — the exact same claiming pattern as
    // IWebhookDeliveryRepository.ClaimDueAsync (see that interface's doc
    // comment for the full concurrency-safety rationale, which applies
    // identically here). "Stale-claimed" (LockedAt older than
    // `staleAfter`) is the recovery path for a message a crashed worker
    // claimed but never finished retrying.
    Task<IReadOnlyList<Message>> ClaimDueForRetryAsync(
        DateTime asOfUtc, int take, string workerId, TimeSpan staleAfter, CancellationToken ct);

    Task AddAsync(Message message, CancellationToken ct);

    // Phase 8, Step 2 — the race-safe counterpart to AddAsync for the
    // idempotent-creation path (MessageService). Returns true once the
    // message is actually persisted. Returns false — instead of throwing —
    // specifically when the insert violated the (InstanceId,
    // ClientMessageId) unique constraint (MessageConfiguration): that
    // means another request with the identical idempotency key won the
    // race and inserted first between MessageService's own
    // GetByClientMessageIdAsync check and this call. Any other failure
    // (a different constraint, a connectivity problem, ...) propagates
    // normally — this only ever swallows the one specific, expected race.
    Task<bool> TryAddAsync(Message message, CancellationToken ct);

    Task UpdateAsync(Message message, CancellationToken ct);
}
