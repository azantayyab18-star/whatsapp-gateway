using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Infrastructure.Persistence;
using WhatsAppGateway.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// "No plaintext secret persistence" is structural, not something a
// repository test can meaningfully exercise at runtime — ApiKey (Domain)
// has no plaintext property to begin with, only KeyHash. These tests
// exercise the active/inactive filtering that actually needs the mapped
// RevokedAt/ExpiresAt fields to work correctly (see ApiKeyRepository's
// comment on why ApiKey.IsActive can't be used directly in a LINQ query).
[Collection(nameof(RepositoryTestCollection))]
public class ApiKeyRepositoryTests : IAsyncLifetime
{
    private readonly PostgresContainerFixture _fixture;
    private GatewayDbContext _context = default!;
    private ApiKeyRepository _repository = default!;

    public ApiKeyRepositoryTests(PostgresContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseNpgsql(_fixture.Container.GetConnectionString())
            .Options;
        _context = new GatewayDbContext(options);
        await _context.Database.MigrateAsync();
        _repository = new ApiKeyRepository(_context);
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private static ApiKey NewApiKey(
        string prefix, DateTime? expiresAt = null, DateTime? revokedAt = null) => new()
    {
        Name = $"test-{Guid.NewGuid():N}",
        KeyPrefix = prefix,
        KeyHash = $"hash-{Guid.NewGuid():N}",
        ExpiresAt = expiresAt,
        RevokedAt = revokedAt
    };

    [Fact]
    public async Task GetActiveByPrefixAsync_finds_a_matching_active_key()
    {
        var prefix = $"pfx_{Guid.NewGuid():N}"[..20];
        var key = NewApiKey(prefix);
        await _repository.AddAsync(Guid.Empty, key, default);

        var candidates = await _repository.GetActiveByPrefixAsync(prefix, default);

        candidates.Should().ContainSingle(k => k.Id == key.Id);
        candidates.Single().KeyHash.Should().Be(key.KeyHash);
    }

    [Fact]
    public async Task GetActiveByPrefixAsync_excludes_revoked_keys()
    {
        var prefix = $"pfx_{Guid.NewGuid():N}"[..20];
        var key = NewApiKey(prefix, revokedAt: DateTime.UtcNow);
        await _repository.AddAsync(Guid.Empty, key, default);

        var candidates = await _repository.GetActiveByPrefixAsync(prefix, default);

        candidates.Should().NotContain(k => k.Id == key.Id);
    }

    [Fact]
    public async Task GetActiveByPrefixAsync_excludes_expired_keys()
    {
        var prefix = $"pfx_{Guid.NewGuid():N}"[..20];
        var key = NewApiKey(prefix, expiresAt: DateTime.UtcNow.AddDays(-1));
        await _repository.AddAsync(Guid.Empty, key, default);

        var candidates = await _repository.GetActiveByPrefixAsync(prefix, default);

        candidates.Should().NotContain(k => k.Id == key.Id);
    }

    [Fact]
    public async Task RevokeAsync_sets_revoked_and_is_idempotent()
    {
        var prefix = $"pfx_{Guid.NewGuid():N}"[..20];
        var key = NewApiKey(prefix);
        await _repository.AddAsync(Guid.Empty, key, default);

        var firstRevoke = await _repository.RevokeAsync(Guid.Empty, key.Id, default);
        firstRevoke.Should().BeTrue();

        var secondRevoke = await _repository.RevokeAsync(Guid.Empty, key.Id, default);
        secondRevoke.Should().BeFalse(); // already revoked — no-op

        (await _repository.GetActiveByPrefixAsync(prefix, default)).Should().BeEmpty();
    }
}
