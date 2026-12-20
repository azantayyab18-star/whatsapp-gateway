namespace WhatsAppGateway.Infrastructure.Configuration;

public class WebhookSecurityOptions : EncryptionOptions
{
    public const string SectionName = "WebhookSecurity";
}

public sealed class ApiKeySecurityOptions : EncryptionOptions
{
    public const string SectionName = "ApiKeySecurity";
    public bool AllowReveal { get; set; } = true;
}

public abstract class EncryptionOptions
{
    public string? EncryptionKeyBase64 { get; set; }
    public string CurrentKeyId { get; set; } = "v1";
    public Dictionary<string, string> PreviousKeys { get; set; } = new(StringComparer.Ordinal);
    public string? LegacyKeyId { get; set; }
}
