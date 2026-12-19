using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Domain.Entities;

public class Instance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string Name { get; set; } = default!;
    public string? PhoneNumber { get; set; }
    public InstanceStatus Status { get; set; } = InstanceStatus.Created;

    // Opaque session reference held by the Go engine. The C# side never
    // parses or stores raw WhatsApp session/auth material itself.
    public string? EngineSessionRef { get; set; }

    public string? LastError { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastConnectedAt { get; set; }
    public DateTime? LastDisconnectedAt { get; set; }

    public ICollection<Message> Messages { get; set; } = new List<Message>();
}
