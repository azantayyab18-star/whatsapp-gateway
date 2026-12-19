using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Domain.Entities;

public class Message
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public Guid InstanceId { get; set; }
    public Instance? Instance { get; set; }

    public string RemoteJid { get; set; } = default!;
    public MessageType MessageType { get; set; }
    public MessageDirection Direction { get; set; }
    public MessageStatus Status { get; set; } = MessageStatus.Pending;

    public string? Body { get; set; }
    public string? MediaUrl { get; set; }

    // The caller-supplied file name / MIME type of an outbound media message,
    // persisted so MessageProcessingWorker's retry sends exactly what the
    // original request asked for (a retried document keeps its name, a
    // retried file keeps an explicit MIME type) instead of nulls.
    public string? FileName { get; set; }
    public string? MimeType { get; set; }
    public string? ExternalMessageId { get; set; }
    public string? ErrorMessage { get; set; }

    // Phase 8, Step 2 — client-supplied idempotency key. Optional (existing
    // callers that never supply one keep behaving exactly as before — see
    // Step 18/backward compatibility): when present, a retry using the same
    // (InstanceId, ClientMessageId) pair returns the original message
    // instead of sending again. Uniqueness is enforced at the database
    // (see MessageConfiguration's filtered unique index), not just checked
    // in application code first — a unique constraint is what actually
    // protects against two concurrent requests racing each other; the
    // application-level check (MessageService) is only a fast-path that
    // avoids an unnecessary engine call for the common, non-racing case.
    public string? ClientMessageId { get; set; }

    // Phase 8, Step 3/4 — retry bookkeeping for the message-processing
    // worker. AttemptCount tracks how many times a *transient* engine
    // failure has been retried (the original synchronous send attempt
    // counts as attempt 1); NextAttemptAt is when Status=Queued becomes
    // due for the worker to retry. Both stay at their defaults (0/null)
    // for a message that either sent successfully on the first try or
    // failed permanently on the first try — this bookkeeping only matters
    // once a message has actually needed a retry.
    public int AttemptCount { get; set; } = 0;
    public DateTime? NextAttemptAt { get; set; }

    // Phase 8, Step 6 — short-lived processing lease, identical in shape
    // and purpose to WebhookDelivery's LockedAt/LockedBy (see that
    // entity's doc comment): lets MessageProcessingWorker safely claim due
    // retries via FOR UPDATE SKIP LOCKED without two worker instances ever
    // retrying the same message concurrently, and recovers automatically
    // if a worker crashes mid-attempt (the lease simply expires).
    public DateTime? LockedAt { get; set; }
    public string? LockedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? ReadAt { get; set; }
}
