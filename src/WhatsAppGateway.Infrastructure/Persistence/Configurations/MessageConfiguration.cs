using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Configurations;

public class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> builder)
    {
        builder.ToTable("Messages");

        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();

        builder.Property(m => m.RemoteJid)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(m => m.MessageType).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(m => m.Direction).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(m => m.Status).IsRequired().HasConversion<string>().HasMaxLength(20);

        // 4096 matches SendTextRequestValidator.MaximumLength(4096) — same
        // constraint as the Application-layer validator, now also at the DB.
        builder.Property(m => m.Body).HasMaxLength(4096);
        builder.Property(m => m.MediaUrl).HasMaxLength(2048);
        // 255 matches SendMediaRequestValidator's FileName limit; 255 is the
        // RFC 6838 upper bound for a MIME type.
        builder.Property(m => m.FileName).HasMaxLength(255);
        builder.Property(m => m.MimeType).HasMaxLength(255);
        builder.Property(m => m.ExternalMessageId).HasMaxLength(255);
        builder.Property(m => m.ErrorMessage).HasMaxLength(2000);

        // Phase 8, Step 2 — client-supplied idempotency key.
        builder.Property(m => m.ClientMessageId).HasMaxLength(255);

        // Phase 8, Step 6 — claiming lease, same shape as
        // WebhookDeliveryConfiguration's LockedAt/LockedBy.
        builder.Property(m => m.LockedAt).HasColumnType("timestamp with time zone");
        builder.Property(m => m.LockedBy).HasMaxLength(200);
        builder.Property(m => m.NextAttemptAt).HasColumnType("timestamp with time zone");

        builder.Property(m => m.CreatedAt).IsRequired().HasColumnType("timestamp with time zone");
        builder.Property(m => m.SentAt).HasColumnType("timestamp with time zone");
        builder.Property(m => m.DeliveredAt).HasColumnType("timestamp with time zone");
        builder.Property(m => m.ReadAt).HasColumnType("timestamp with time zone");

        // Primary access pattern: "messages for this instance, most recent
        // first" (pagination for GET-style history views). This composite
        // index's leftmost column also serves as the FK index for
        // InstanceId, so no separate single-column index is added.
        builder.HasIndex(m => new { m.InstanceId, m.CreatedAt });
        builder.HasIndex(m => m.UserId);

        // Queue/worker read (GetByStatusAsync) is served by the composite
        // (Status, NextAttemptAt, LockedAt) index below, whose leftmost
        // column covers a plain Status-only filter too — no separate
        // single-column index needed.
        // Matches inbound delivery/read-status events (from the WhatsApp
        // engine) back to the outbound Message they belong to. Filtered
        // because this column is null until a message is actually sent.
        builder.HasIndex(m => m.ExternalMessageId)
            .HasFilter("\"ExternalMessageId\" IS NOT NULL");

        // Phase 8, Step 2 — enforces idempotency at the database, not just
        // in application code (a unique constraint is what actually
        // protects against two concurrent requests racing each other; see
        // Message.ClientMessageId's doc comment). Scoped per-instance
        // (not globally unique) since two different instances legitimately
        // might use overlapping client-generated keys. Filtered because
        // most messages have no client key at all (backward compatible —
        // see Step 18) and NULL must never collide with NULL.
        builder.HasIndex(m => new { m.InstanceId, m.ClientMessageId })
            .IsUnique()
            .HasFilter("\"ClientMessageId\" IS NOT NULL");

        // Phase 8, Step 6 — the message-processing worker's claim query
        // (MessageProcessingWorker/MessageRepository.ClaimDueForRetryAsync):
        // "Queued, due, not currently locked" — same shape as
        // WebhookDeliveryConfiguration's composite claim index.
        builder.HasIndex(m => new { m.Status, m.NextAttemptAt, m.LockedAt });

        builder.HasOne(m => m.Instance)
            .WithMany(i => i.Messages)
            .HasForeignKey(m => m.InstanceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(m => m.User)
            .WithMany()
            .HasForeignKey(m => m.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
