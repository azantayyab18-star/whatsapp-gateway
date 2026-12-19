namespace WhatsAppGateway.Domain.Entities;

public class Webhook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string Url { get; set; } = default!;

    // Comma-separated list of subscribed event names, e.g. "message.received,message.delivered"
    public string Events { get; set; } = default!;

    public string SecretHash { get; set; } = default!;

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<WebhookDelivery> Deliveries { get; set; } = new List<WebhookDelivery>();
}
