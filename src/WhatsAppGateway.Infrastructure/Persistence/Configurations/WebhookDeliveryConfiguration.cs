using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Configurations;

public class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("WebhookDeliveries");

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();

        builder.Property(d => d.EventId).IsRequired().HasMaxLength(100);
        builder.Property(d => d.EventType).IsRequired().HasMaxLength(100);

        // Left unbounded (text): this holds the serialized event payload,
        // and size varies with message/media content — no fixed cap is
        // established anywhere else in the domain.
        builder.Property(d => d.Payload).IsRequired();

        builder.Property(d => d.AttemptCount).IsRequired();
        builder.Property(d => d.Success).IsRequired();
        builder.Property(d => d.LastError).HasMaxLength(2000);

        builder.Property(d => d.CreatedAt).IsRequired().HasColumnType("timestamp with time zone");
        builder.Property(d => d.NextAttemptAt).HasColumnType("timestamp with time zone");
        builder.Property(d => d.DeliveredAt).HasColumnType("timestamp with time zone");

        // Phase 7 claiming lease — see the entity's doc comment. LockedBy
        // holds a worker-instance identifier (host name + process id by
        // default), useful for observability ("who's holding this?"), not
        // parsed/relied upon for correctness — the lease *timestamp* is
        // what claiming logic actually reasons about.
        builder.Property(d => d.LockedAt).HasColumnType("timestamp with time zone");
        builder.Property(d => d.LockedBy).HasMaxLength(200);

        // The domain has no Status enum on WebhookDelivery — Success (bool)
        // and NextAttemptAt are the fields that actually drive retry logic,
        // so that pair is what's indexed, matching the retry worker's real
        // polling query ("undelivered, next attempt due"), rather than
        // inventing a Status field the model doesn't have.
        builder.HasIndex(d => new { d.Success, d.NextAttemptAt });

        // Phase 7 — the claiming query additionally filters on LockedAt
        // (NULL or stale); indexed alongside the pair above so the claim
        // CTE (ClaimDueAsync) stays an index scan under concurrent workers.
        builder.HasIndex(d => new { d.Success, d.NextAttemptAt, d.LockedAt });

        builder.HasOne(d => d.Webhook)
            .WithMany(w => w.Deliveries)
            .HasForeignKey(d => d.WebhookId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(d => d.User)
            .WithMany()
            .HasForeignKey(d => d.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(d => new { d.UserId, d.Success, d.NextAttemptAt });
        // EF Core adds an index on WebhookId (the FK) by convention automatically.
    }
}
