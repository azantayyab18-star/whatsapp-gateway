namespace WhatsAppGateway.Domain.Entities;

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = default!;
    public string NormalizedEmail { get; set; } = default!;
    public string PasswordHash { get; set; } = default!;
    public string DisplayName { get; set; } = default!;
    public bool IsEmailVerified { get; set; }
    public bool IsAdmin { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
    public int DailyMessageLimit { get; set; } = 100;
    public int MaxInstances { get; set; } = 2;

    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
}
