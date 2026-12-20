using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Application.Repositories;

public interface IMessageRepository
{
    Task<Message?> GetByIdAsync(Guid userId, Guid id, CancellationToken ct);
    Task<Message?> GetByExternalMessageIdAsync(
        Guid userId, Guid instanceId, string externalMessageId, CancellationToken ct);
    Task<Message?> GetByClientMessageIdAsync(
        Guid userId, Guid instanceId, string clientMessageId, CancellationToken ct);
    Task<IReadOnlyList<Message>> GetByInstanceAsync(
        Guid userId, Guid instanceId, int skip, int take, CancellationToken ct);
    Task<IReadOnlyList<Message>> GetByStatusAsync(
        Guid userId, MessageStatus status, int take, CancellationToken ct);

    // System-wide queue discovery for background workers. Each returned row
    // carries its UserId, which must scope every subsequent operation.
    Task<int> RecoverPendingAsync(DateTime nowUtc, TimeSpan pendingAge, CancellationToken ct);
    Task<IReadOnlyList<Message>> ClaimDueForRetryAsync(
        DateTime asOfUtc, int take, string workerId, TimeSpan staleAfter, CancellationToken ct);

    Task<Result<Message>> AddOutboundWithinLimitAsync(Guid userId, Message message, CancellationToken ct);
    Task AddAsync(Guid userId, Message message, CancellationToken ct);
    Task<bool> TryAddAsync(Guid userId, Message message, CancellationToken ct);
    Task UpdateAsync(Guid userId, Message message, CancellationToken ct);
}
