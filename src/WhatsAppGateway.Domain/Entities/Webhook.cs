namespace WhatsAppGateway.Domain.Entities;

public class Webhook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string Url { get; set; } = default!;

    // Comma-separated list of subscribed event names, e.g. "message.received,message.delivered"
    public string Events { get; set; } = default!;

    // Phase 7: despite the field name (kept for backward compatibility with
    // the existing column/tests), this holds an AES-256-GCM ciphertext of
    // the secret (base64: nonce + tag + ciphertext), NOT a one-way hash —
    // see IWebhookSecretProtector. A one-way hash cannot be reversed to
    // HMAC-sign outgoing deliveries, which is what this secret is actually
    // for (see docs/security.md). Never returned via the API after creation.
    public string SecretHash { get; set; } = default!;

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<WebhookDelivery> Deliveries { get; set; } = new List<WebhookDelivery>();
}
