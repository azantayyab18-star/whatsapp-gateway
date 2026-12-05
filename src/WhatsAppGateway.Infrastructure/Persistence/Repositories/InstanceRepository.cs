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

    public Task<Instance?> GetByIdAsync(Guid id, CancellationToken ct) =>
        _context.Instances.FirstOrDefaultAsync(i => i.Id == id, ct);

    public Task<Instance?> GetByNameAsync(string name, CancellationToken ct) =>
        _context.Instances.FirstOrDefaultAsync(i => i.Name == name, ct);

    public async Task<IReadOnlyList<Instance>> GetAllAsync(CancellationToken ct) =>
        await _context.Instances
            .AsNoTracking()
            .OrderBy(i => i.Name)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Instance>> GetActiveAsync(CancellationToken ct) =>
        await _context.Instances
            .AsNoTracking()
            .Where(i => i.Status == InstanceStatus.Connected)
            .OrderBy(i => i.Name)
            .ToListAsync(ct);

    public Task<bool> ExistsByNameAsync(string name, CancellationToken ct) =>
        _context.Instances.AnyAsync(i => i.Name == name, ct);

    public async Task AddAsync(Instance instance, CancellationToken ct)
    {
        _context.Instances.Add(instance);
        await _context.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(Instance instance, CancellationToken ct)
    {
        _context.Instances.Update(instance);
        await _context.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct)
    {
        var instance = await _context.Instances.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (instance is null)
        {
            return false;
        }

        _context.Instances.Remove(instance);
        await _context.SaveChangesAsync(ct);
        return true;
    }
}
