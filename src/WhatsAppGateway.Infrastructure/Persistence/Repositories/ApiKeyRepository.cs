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

    public Task<ApiKey?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct) =>
        _context.ApiKeys.FirstOrDefaultAsync(k => k.Id == id && k.UserId == userId, ct);

    public async Task<IReadOnlyList<ApiKey>> GetAllAsync(Guid userId, CancellationToken ct) =>
        await _context.ApiKeys
            .AsNoTracking()
            .Where(k => k.UserId == userId)
            .OrderByDescending(k => k.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ApiKey>> GetActiveByPrefixAsync(string keyPrefix, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await _context.ApiKeys
            .AsNoTracking()
            .Where(k => k.KeyPrefix == keyPrefix
                        && k.RevokedAt == null
                        && (k.ExpiresAt == null || k.ExpiresAt > now)
                        && k.User != null && k.User.IsActive)
            .ToListAsync(ct);
    }

    public async Task<bool> UpgradeHashAsync(Guid id, string oldHash, string newHash, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await _context.ApiKeys
            .Where(k => k.Id == id && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now)
                && k.User != null && k.User.IsActive && (k.KeyHash == oldHash || k.KeyHash == newHash))
            .ExecuteUpdateAsync(setters => setters.SetProperty(k => k.KeyHash, newHash), ct) == 1;
    }

    public async Task AddAsync(Guid userId, ApiKey apiKey, CancellationToken ct)
    {
        if (apiKey.UserId != userId)
        {
            throw new InvalidOperationException("The API key owner does not match the current user.");
        }

        _context.ApiKeys.Add(apiKey);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> RevokeAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var apiKey = await _context.ApiKeys.FirstOrDefaultAsync(k => k.Id == id && k.UserId == userId, ct);
        if (apiKey is null || apiKey.RevokedAt is not null)
        {
            return false;
        }

        apiKey.RevokedAt = DateTime.UtcNow;
        apiKey.ProtectedKey = null;
        await _context.SaveChangesAsync(ct);
        return true;
    }
}
