using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class RefreshTokenRepository : IRefreshTokenRepository
{
    private readonly GatewayDbContext _context;

    public RefreshTokenRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct) =>
        _context.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);

    public async Task AddAsync(RefreshToken token, CancellationToken ct)
    {
        _context.RefreshTokens.Add(token);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> RotateAsync(RefreshToken current, RefreshToken replacement, CancellationToken ct)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);
        await LockAccountAsync(current.UserId, ct);
        var revokedAt = DateTime.UtcNow;
        var updated = await _context.RefreshTokens
            .Where(t => t.Id == current.Id && t.RevokedAt == null && t.ExpiresAt > revokedAt)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, revokedAt).SetProperty(t => t.WasRotated, true), ct);

        if (updated != 1)
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        _context.RefreshTokens.Add(replacement);
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task RevokeAllForUserAsync(Guid userId, CancellationToken ct)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);
        await LockAccountAsync(userId, ct);
        var now = DateTime.UtcNow;
        await _context.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await transaction.CommitAsync(ct);
    }

    private Task LockAccountAsync(Guid userId, CancellationToken ct) =>
        _context.Users.FromSqlInterpolated($"""SELECT * FROM "Users" WHERE "Id" = {userId} FOR UPDATE""")
            .AsNoTracking().SingleAsync(ct);

    public async Task RevokeAsync(Guid userId, string tokenHash, CancellationToken ct)
    {
        var revokedAt = DateTime.UtcNow;
        await _context.RefreshTokens
            .Where(t => t.UserId == userId && t.TokenHash == tokenHash && t.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, revokedAt), ct);
    }
}
