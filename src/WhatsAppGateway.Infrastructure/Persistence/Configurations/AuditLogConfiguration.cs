using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Configurations;

public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("AuditLogs");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();

        builder.Property(a => a.Action).IsRequired().HasMaxLength(100);
        builder.Property(a => a.Actor).HasMaxLength(100);

        // Left unbounded (text): freeform, size varies by what's logged.
        builder.Property(a => a.Details);

        builder.Property(a => a.CreatedAt).IsRequired().HasColumnType("timestamp with time zone");

        // Audit logs are read by recency (dashboards, incident review) and
        // filtered by action type. The current domain has no InstanceId or
        // user foreign key on this entity — Actor is a plain string, not a
        // reference — so no relationship is added; that would be inventing
        // a link the model doesn't have.
        builder.HasIndex(a => a.CreatedAt);
        builder.HasIndex(a => a.Action);
    }
}
