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

    public DateTime? LockedAt { get; set; }
    public string? LockedBy { get; set; }
}
