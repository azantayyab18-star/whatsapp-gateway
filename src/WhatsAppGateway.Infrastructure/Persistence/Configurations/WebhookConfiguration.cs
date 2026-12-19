using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Configurations;

public class WebhookConfiguration : IEntityTypeConfiguration<Webhook>
{
    public void Configure(EntityTypeBuilder<Webhook> builder)
    {
        builder.ToTable("Webhooks");

        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever();

        builder.Property(w => w.Url).IsRequired().HasMaxLength(2048);

        // Comma-separated event names from a small fixed set (see
        // RegisterWebhookRequestValidator) — 500 chars comfortably covers
        // every event name subscribed at once, with margin.
        builder.Property(w => w.Events).IsRequired().HasMaxLength(500);

        builder.Property(w => w.SecretHash).IsRequired().HasMaxLength(256);
        builder.Property(w => w.IsActive).IsRequired();

        builder.Property(w => w.CreatedAt).IsRequired().HasColumnType("timestamp with time zone");

        // Delivery worker's primary filter: only fan events out to active webhooks.
        builder.HasIndex(w => w.IsActive);
        builder.HasIndex(w => w.UserId);

        builder.HasOne(w => w.User)
            .WithMany()
            .HasForeignKey(w => w.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deliberately no relationship to Instance: webhooks are scoped to
        // the owning user rather than to one instance.

        // The Webhook -> WebhookDelivery relationship is configured from the
        // dependent side, in WebhookDeliveryConfiguration.
    }
}
