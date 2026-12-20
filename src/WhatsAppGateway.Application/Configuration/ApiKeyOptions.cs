namespace WhatsAppGateway.Application.Configuration;

public sealed record ApiKeyOptions(string HashSecret, bool AllowReveal = true);
