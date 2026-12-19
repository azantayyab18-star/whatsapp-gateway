using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class UserRepository : IUserRepository
{
    private readonly GatewayDbContext _context;

    public UserRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct) =>
        _context.Users.FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task<User?> GetByNormalizedEmailAsync(string normalizedEmail, CancellationToken ct) =>
        _context.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, ct);

    public async Task<bool> TryAddAsync(User user, CancellationToken ct)
    {
        _context.Users.Add(user);
        try
        {
            await _context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (
            ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg &&
            (pg.ConstraintName == "IX_Users_NormalizedEmail" || pg.ConstraintName == "IX_Users_Email"))
        {
            _context.Entry(user).State = EntityState.Detached;
            return false;
        }
    }

    public async Task UpdateAsync(User user, CancellationToken ct)
    {
        _context.Users.Update(user);
        await _context.SaveChangesAsync(ct);
    }
}
