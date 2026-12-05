using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class ApiKeyRepository : IApiKeyRepository
{
    private readonly GatewayDbContext _context;

    public ApiKeyRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<ApiKey?> GetByIdAsync(Guid id, CancellationToken ct) =>
        _context.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);

    public async Task<IReadOnlyList<ApiKey>> GetActiveByPrefixAsync(string keyPrefix, CancellationToken ct)
    {
        // ApiKey.IsActive is a get-only computed property (RevokedAt is null
        // && (ExpiresAt is null || ExpiresAt > DateTime.UtcNow)) with no
        // backing column — EF Core can't reliably translate an arbitrary
        // property getter into SQL, so `.Where(k => k.IsActive)` risks a
        // runtime translation failure. This replicates that exact logic
        // using the mapped fields directly instead. Keep this in sync with
        // ApiKey.IsActive if that definition ever changes.
        var now = DateTime.UtcNow;

        return await _context.ApiKeys
            .AsNoTracking()
            .Where(k => k.KeyPrefix == keyPrefix
                        && k.RevokedAt == null
                        && (k.ExpiresAt == null || k.ExpiresAt > now))
            .ToListAsync(ct);
    }

    public async Task AddAsync(ApiKey apiKey, CancellationToken ct)
    {
        _context.ApiKeys.Add(apiKey);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> RevokeAsync(Guid id, CancellationToken ct)
    {
        var apiKey = await _context.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);
        if (apiKey is null || apiKey.RevokedAt is not null)
        {
            return false;
        }

        apiKey.RevokedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync(ct);
        return true;
    }
}
