namespace WhatsAppGateway.Infrastructure.Configuration;

public class WebhookSecurityOptions
{
    public const string SectionName = "WebhookSecurity";

    public string? EncryptionKeyBase64 { get; set; }
    public string CurrentKeyId { get; set; } = "v1";
    public Dictionary<string, string> PreviousKeys { get; set; } = new(StringComparer.Ordinal);
    public string? LegacyKeyId { get; set; }
}
