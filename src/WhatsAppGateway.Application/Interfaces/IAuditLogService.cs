using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

// Did not exist before Phase 4 — same situation as IWebhookDeliveryService.
public interface IAuditLogService
{
    Task<Result<AuditLogDto>> RecordAsync(RecordAuditEntryRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<AuditLogDto>>> GetRecentAsync(int take, CancellationToken ct);
}
