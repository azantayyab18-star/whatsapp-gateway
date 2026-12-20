namespace WhatsAppGateway.Domain.Entities;

public class ApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string Name { get; set; } = default!;

    public Guid? InstanceId { get; set; }
    public Instance? Instance { get; set; }
    public string? ProtectedKey { get; set; }

    // Authentication uses the hash, even when a separate encrypted copy is available.
    public string KeyHash { get; set; } = default!;
    public string KeyPrefix { get; set; } = default!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    public bool IsActive => RevokedAt is null && (ExpiresAt is null || ExpiresAt > DateTime.UtcNow);
}
