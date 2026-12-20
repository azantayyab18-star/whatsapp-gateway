namespace WhatsAppGateway.Domain.Entities;

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }

    // SHA-256 of the opaque token. The plaintext token is returned only when
    // issued and is never persisted or logged.
    public string TokenHash { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public bool WasRotated { get; set; }
    public DateTime? RevokedAt { get; set; }
}
