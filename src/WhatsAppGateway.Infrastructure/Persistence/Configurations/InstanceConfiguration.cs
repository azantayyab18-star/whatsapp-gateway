using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Configurations;

public class InstanceConfiguration : IEntityTypeConfiguration<Instance>
{
    public void Configure(EntityTypeBuilder<Instance> builder)
    {
        builder.ToTable("Instances");

        builder.HasKey(i => i.Id);
        // Guid.NewGuid() is assigned by the entity itself (property initializer),
        // never by the database — no identity/sequence generation wanted here.
        builder.Property(i => i.Id).ValueGeneratedNever();

        // 100 matches CreateInstanceRequestValidator.MaximumLength(100) in the
        // Application layer — same constraint, now also enforced at the DB.
        builder.Property(i => i.Name)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(i => i.PhoneNumber)
            .HasMaxLength(20);

        builder.Property(i => i.Status)
            .IsRequired()
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(i => i.EngineSessionRef)
            .HasMaxLength(512);

        builder.Property(i => i.LastError)
            .HasMaxLength(2000);

        // timestamptz, not the Npgsql default of "timestamp without time zone":
        // every timestamp in this domain is DateTime.UtcNow (Kind=Utc), and
        // Npgsql 6+ no longer auto-assumes UTC for the timezone-less column
        // type, so this avoids a real runtime mismatch, not just a style choice.
        builder.Property(i => i.CreatedAt).IsRequired().HasColumnType("timestamp with time zone");
        builder.Property(i => i.UpdatedAt).IsRequired().HasColumnType("timestamp with time zone");
        builder.Property(i => i.LastConnectedAt).HasColumnType("timestamp with time zone");
        builder.Property(i => i.LastDisconnectedAt).HasColumnType("timestamp with time zone");

        builder.HasIndex(i => i.UserId);
        // Names are unique within a tenant, not across unrelated users.
        builder.HasIndex(i => new { i.UserId, i.Name }).IsUnique();

        builder.HasOne(i => i.User)
            .WithMany()
            .HasForeignKey(i => i.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The Instance -> Message relationship is configured from the
        // dependent side, in MessageConfiguration (HasForeignKey lives
        // there) — not duplicated here.
    }
}
