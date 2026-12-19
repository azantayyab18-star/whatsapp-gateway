using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IMessageService
{
    Task<Result<SendMessageResponse>> SendTextAsync(
        Guid userId, Guid instanceId, SendTextRequest request, CancellationToken ct);
    Task<Result<SendMessageResponse>> SendMediaAsync(
        Guid userId, Guid instanceId, SendMediaRequest request, CancellationToken ct);
    Task<Result<SendMessageResponse>> SendDocumentAsync(
        Guid userId, Guid instanceId, SendMediaRequest request, CancellationToken ct);
    Task<Result<MessageDto>> GetAsync(Guid userId, Guid messageId, CancellationToken ct);
    Task<Result<IReadOnlyList<MessageDto>>> GetByInstanceAsync(
        Guid userId, Guid instanceId, int skip, int take, CancellationToken ct);
    Task RetryPendingAsync(Guid userId, Guid messageId, CancellationToken ct);
}
