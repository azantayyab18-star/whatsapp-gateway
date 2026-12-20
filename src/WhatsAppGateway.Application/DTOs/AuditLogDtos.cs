namespace WhatsAppGateway.Application.DTOs;

public sealed record AuditLogDto(Guid Id, string Action, string? Actor, string? Details, DateTime CreatedAt, string? ClientIp = null);

public sealed record RecordAuditEntryRequest(string Action, string? Actor, string? Details);
