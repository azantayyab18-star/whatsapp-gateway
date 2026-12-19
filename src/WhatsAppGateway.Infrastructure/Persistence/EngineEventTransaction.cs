using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Infrastructure.Persistence;

public sealed class EngineEventTransaction(GatewayDbContext db) : IEngineEventTransaction
{
    public async Task ExecuteAsync(Func<Task> persist, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await persist();
        await transaction.CommitAsync(ct);
    }
}
