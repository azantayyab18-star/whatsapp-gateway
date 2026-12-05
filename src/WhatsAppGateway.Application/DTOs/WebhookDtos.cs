namespace WhatsAppGateway.Application.DTOs;

public sealed record RegisterWebhookRequest(string Url, IReadOnlyList<string> Events, string Secret);

public sealed record WebhookDto(Guid Id, string Url, IReadOnlyList<string> Events, bool IsActive, DateTime CreatedAt);
