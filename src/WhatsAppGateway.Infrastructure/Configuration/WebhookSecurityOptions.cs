namespace WhatsAppGateway.Infrastructure.Configuration;

public class WebhookSecurityOptions
{
    public const string SectionName = "WebhookSecurity";

    // Base64-encoded 32-byte (256-bit) AES key used to encrypt/decrypt
    // webhook secrets at rest (AesGcmWebhookSecretProtector). Sourced from
    // configuration/environment only — WebhookSecurity:EncryptionKey or the
    // WEBHOOK_SECRET_ENCRYPTION_KEY env var — never hard-coded, never
    // committed. Generate one with:
    //   openssl rand -base64 32
    // Rotating this key invalidates every previously stored webhook
    // secret (they can no longer be decrypted) — see docs/security.md for
    // the rotation procedure. Left null by default so startup fails fast
    // (AesGcmWebhookSecretProtector's constructor throws) rather than
    // silently running with no encryption.
    public string? EncryptionKeyBase64 { get; set; }
}
