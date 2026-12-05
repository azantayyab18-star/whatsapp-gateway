namespace WhatsAppGateway.Application.Interfaces;

// Phase 7 — reversible protection for webhook secrets. The delivery worker
// needs the *plaintext* secret back at delivery time to HMAC-sign each
// outgoing payload (Step 7); a one-way hash (Phase 4's original SHA-256
// approach — see the Phase 4 report's flagged, unresolved design gap)
// cannot support that, since it can never be reversed. Implemented in
// Infrastructure (AesGcmWebhookSecretProtector) using a key sourced only
// from configuration/environment, never source control — see
// docs/security.md.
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
