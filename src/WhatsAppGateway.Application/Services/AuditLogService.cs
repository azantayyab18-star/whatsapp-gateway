using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Services;

public class AuditLogService : IAuditLogService
{
    private readonly IAuditLogRepository _repository;

    public AuditLogService(IAuditLogRepository repository)
    {
        _repository = repository;
    }

    public async Task<Result<AuditLogDto>> RecordAsync(
        Guid userId, RecordAuditEntryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Action))
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, "action is required.");
        }

        var entry = new AuditLog
        {
            UserId = userId,
            Action = request.Action,
            Actor = request.Actor,
            Details = request.Details
        };

        await _repository.AddAsync(userId, entry, ct);
        return Result<AuditLogDto>.Success(ToDto(entry));
    }

    public async Task<Result<IReadOnlyList<AuditLogDto>>> GetRecentAsync(
        Guid userId, int take, CancellationToken ct)
    {
        var entries = await _repository.GetRecentAsync(userId, take, ct);
        return Result<IReadOnlyList<AuditLogDto>>.Success(entries.Select(ToDto).ToList());
    }

    private static AuditLogDto ToDto(AuditLog a) => new(a.Id, a.Action, a.Actor, a.Details, a.CreatedAt, a.ClientIp);
}
