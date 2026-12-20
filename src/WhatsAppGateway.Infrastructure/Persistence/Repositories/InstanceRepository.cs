using WhatsAppGateway.Application.Common;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Infrastructure.Persistence.Repositories;

public class InstanceRepository : IInstanceRepository
{
    private readonly GatewayDbContext _context;

    public InstanceRepository(GatewayDbContext context)
    {
        _context = context;
    }

    public Task<Instance?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct) =>
        _context.Instances.FirstOrDefaultAsync(i => i.Id == id && i.UserId == userId, ct);

    public Task<Instance?> GetByNameAsync(Guid userId, string name, CancellationToken ct) =>
        _context.Instances.FirstOrDefaultAsync(i => i.UserId == userId && i.Name == name, ct);

    public async Task<IReadOnlyList<Instance>> GetAllAsync(Guid userId, CancellationToken ct) =>
        await _context.Instances
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .OrderBy(i => i.Name)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Instance>> GetActiveAsync(Guid userId, CancellationToken ct) =>
        await _context.Instances
            .AsNoTracking()
            .Where(i => i.UserId == userId && i.Status == InstanceStatus.Connected)
            .OrderBy(i => i.Name)
            .ToListAsync(ct);

    public Task<bool> ExistsByNameAsync(Guid userId, string name, CancellationToken ct) =>
        _context.Instances.AnyAsync(i => i.UserId == userId && i.Name == name, ct);

    public Task<Guid?> GetUserIdByIdAsync(Guid id, CancellationToken ct) =>
        _context.Instances.Where(i => i.Id == id).Select(i => (Guid?)i.UserId).FirstOrDefaultAsync(ct);

    public async Task<Result<Instance>> CreateWithinLimitAsync(Guid userId, Instance instance, CancellationToken ct)
    {
        // Serialize quota checks and inserts for the same account.
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);
        var user = await _context.Users
            .FromSqlInterpolated($"""SELECT * FROM "Users" WHERE "Id" = {userId} FOR UPDATE""")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (user is null || !user.IsActive)
        {
            return AppError.Unauthorized("The account is unavailable.");
        }

        if (await ExistsByNameAsync(userId, instance.Name, ct))
        {
            return AppError.Conflict(ErrorCodes.InstanceAlreadyExists, $"An instance named '{instance.Name}' already exists.");
        }

        var count = await _context.Instances.CountAsync(i => i.UserId == userId, ct);
        var limit = userId == Guid.Empty ? user.MaxInstances : Math.Min(user.MaxInstances, 2);
        if (count >= limit)
        {
            return AppError.Conflict(ErrorCodes.InstanceLimitReached, "The account has reached its instance limit.");
        }

        await AddAsync(userId, instance, ct);
        await transaction.CommitAsync(ct);
        return Result<Instance>.Success(instance);
    }

    public async Task AddAsync(Guid userId, Instance instance, CancellationToken ct)
    {
        EnsureOwner(userId, instance.UserId);
        _context.Instances.Add(instance);
        await _context.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(Guid userId, Instance instance, CancellationToken ct)
    {
        EnsureOwner(userId, instance.UserId);
        _context.Instances.Update(instance);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var instance = await _context.Instances.FirstOrDefaultAsync(i => i.Id == id && i.UserId == userId, ct);
        if (instance is null)
        {
            return false;
        }

        _context.Instances.Remove(instance);
        await _context.SaveChangesAsync(ct);
        return true;
    }

    private static void EnsureOwner(Guid userId, Guid entityUserId)
    {
        if (entityUserId != userId)
        {
            throw new InvalidOperationException("The instance owner does not match the current user.");
        }
    }
}
