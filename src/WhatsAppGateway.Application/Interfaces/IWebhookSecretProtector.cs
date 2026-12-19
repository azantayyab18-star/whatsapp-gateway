namespace WhatsAppGateway.Application.Interfaces;

public interface IWebhookSecretProtector
{
    // Returns ciphertext safe to store at rest (Webhook.SecretHash).
    string Protect(string plaintextSecret);

    // Recovers the original plaintext secret from what Protect returned.
    // Throws CryptographicException (or FormatException for malformed
    // input) if the stored value was tampered with or corrupted — this is
    // authenticated encryption (AES-GCM), so that failure is detected
    // rather than silently producing a wrong signature.
    string Unprotect(string protectedSecret);
}
