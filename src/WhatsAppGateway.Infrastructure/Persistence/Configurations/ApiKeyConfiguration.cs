using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Configurations;

public class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> builder)
    {
        builder.ToTable("ApiKeys");

        builder.HasKey(k => k.Id);
        builder.Property(k => k.Id).ValueGeneratedNever();

        builder.Property(k => k.Name).IsRequired().HasMaxLength(100);
        builder.Property(k => k.KeyHash).IsRequired().HasMaxLength(256);
        builder.Property(k => k.KeyPrefix).IsRequired().HasMaxLength(20);

        builder.Property(k => k.CreatedAt).IsRequired().HasColumnType("timestamp with time zone");
        builder.Property(k => k.ExpiresAt).HasColumnType("timestamp with time zone");
        builder.Property(k => k.RevokedAt).HasColumnType("timestamp with time zone");

        // IsActive is a get-only, expression-bodied property with no setter
        // or backing field (derived from RevokedAt/ExpiresAt) — EF Core's
        // convention would not include it in the model anyway, since there's
        // no way to materialize a value into it. Ignored explicitly so that
        // stays true on purpose rather than by accident of convention.
        builder.Ignore(k => k.IsActive);

        // Fast lookup path for auth: narrow candidates by prefix before
        // hashing/comparing the presented key. Not unique — nothing in the
        // domain establishes prefix uniqueness, so this is a lookup
        // accelerator, not a uniqueness guarantee. Preserves Phase 1's
        // existing (non-unique) index.
        builder.HasIndex(k => k.KeyPrefix);
        builder.HasIndex(k => k.UserId);

        builder.HasOne(k => k.User)
            .WithMany()
            .HasForeignKey(k => k.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
