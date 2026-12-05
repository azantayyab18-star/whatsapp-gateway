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

    public async Task<Result<AuditLogDto>> RecordAsync(RecordAuditEntryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Action))
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, "action is required.");
        }

        // Deliberately no automatic wiring from other services yet (e.g.
        // InstanceService calling this on every create/delete) — that's a
        // cross-cutting policy decision (which actions get audited, in what
        // words) that Phase 4's scope doesn't ask for and that belongs with
        // whichever phase actually needs it. This service is complete and
        // usable on its own either way.
        var entry = new AuditLog
        {
            Action = request.Action,
            Actor = request.Actor,
            Details = request.Details
        };

        await _repository.AddAsync(entry, ct);
        return Result<AuditLogDto>.Success(ToDto(entry));
    }

    public async Task<Result<IReadOnlyList<AuditLogDto>>> GetRecentAsync(int take, CancellationToken ct)
    {
        var entries = await _repository.GetRecentAsync(take, ct);
        return Result<IReadOnlyList<AuditLogDto>>.Success(entries.Select(ToDto).ToList());
    }

    private static AuditLogDto ToDto(AuditLog a) => new(a.Id, a.Action, a.Actor, a.Details, a.CreatedAt);
}
