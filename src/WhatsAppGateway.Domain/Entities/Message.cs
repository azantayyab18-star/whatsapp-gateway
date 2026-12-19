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

    public string? ClientMessageId { get; set; }

    public int AttemptCount { get; set; } = 0;
    public DateTime? NextAttemptAt { get; set; }

    public DateTime? LockedAt { get; set; }
    public string? LockedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? ReadAt { get; set; }
}
