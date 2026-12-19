using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IAuditLogService
{
    Task<Result<AuditLogDto>> RecordAsync(Guid userId, RecordAuditEntryRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<AuditLogDto>>> GetRecentAsync(Guid userId, int take, CancellationToken ct);
}
