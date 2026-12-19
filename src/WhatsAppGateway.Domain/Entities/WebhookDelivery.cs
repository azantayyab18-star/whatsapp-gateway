namespace WhatsAppGateway.Domain.Entities;

public class WebhookDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public Guid WebhookId { get; set; }
    public Webhook? Webhook { get; set; }

    public string EventId { get; set; } = default!;
    public string EventType { get; set; } = default!;
    public string Payload { get; set; } = default!;

    public int AttemptCount { get; set; } = 0;
    public bool Success { get; set; } = false;
    public int? LastHttpStatus { get; set; }
    public string? LastError { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? NextAttemptAt { get; set; }
    public DateTime? DeliveredAt { get; set; }

    // Phase 7 — short-lived processing lease so two worker instances can
    // never deliver the same attempt concurrently (see
    // IWebhookDeliveryRepository.ClaimDueAsync). Set together when a worker
    // claims this row; cleared together once that attempt's outcome is
    // recorded. A lease older than the worker's configured lease duration
    // is treated as abandoned (worker crashed/was killed mid-attempt) and
    // becomes claimable again — this is the recovery path, not a special
    // "stuck" state that needs manual intervention.
    public DateTime? LockedAt { get; set; }
    public string? LockedBy { get; set; }
}
