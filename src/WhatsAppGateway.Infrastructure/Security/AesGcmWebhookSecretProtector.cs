using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Infrastructure.Configuration;

namespace WhatsAppGateway.Infrastructure.Security;

// AES-256-GCM: authenticated encryption, so a tampered/corrupted stored
// value throws (CryptographicException) instead of silently decrypting
// into garbage that would then get used as an HMAC-signing key. Wire
// format is a single base64 string — same shape the pre-Phase-7 SHA-256
// hash already occupied in Webhook.SecretHash, so no column type change is
// needed: [12-byte nonce][16-byte tag][ciphertext].
public class AesGcmWebhookSecretProtector : IWebhookSecretProtector
{
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;

    private readonly byte[] _key;

    public AesGcmWebhookSecretProtector(IOptions<WebhookSecurityOptions> options)
    {
        var keyBase64 = options.Value.EncryptionKeyBase64;
        if (string.IsNullOrWhiteSpace(keyBase64))
        {
            throw new InvalidOperationException(
                "No webhook secret encryption key configured. Set WebhookSecurity:EncryptionKey or " +
                "WEBHOOK_SECRET_ENCRYPTION_KEY to a base64-encoded 32-byte (AES-256) key.");
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(keyBase64);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException(
                "WebhookSecurity:EncryptionKey / WEBHOOK_SECRET_ENCRYPTION_KEY is not valid base64.", ex);
        }

        if (key.Length != 32)
        {
            throw new InvalidOperationException(
                $"WebhookSecurity:EncryptionKey must decode to exactly 32 bytes (AES-256); got {key.Length}.");
        }

        _key = key;
    }

    public string Protect(string plaintextSecret)
    {
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintextSecret);
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSizeBytes];

        using (var aesGcm = new AesGcm(_key, TagSizeBytes))
        {
            aesGcm.Encrypt(nonce, plaintextBytes, ciphertext, tag);
        }

        var combined = new byte[NonceSizeBytes + TagSizeBytes + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, NonceSizeBytes);
        Buffer.BlockCopy(tag, 0, combined, NonceSizeBytes, TagSizeBytes);
        Buffer.BlockCopy(ciphertext, 0, combined, NonceSizeBytes + TagSizeBytes, ciphertext.Length);

        return Convert.ToBase64String(combined);
    }

    public string Unprotect(string protectedSecret)
    {
        var combined = Convert.FromBase64String(protectedSecret);
        if (combined.Length < NonceSizeBytes + TagSizeBytes)
        {
            throw new CryptographicException("Stored webhook secret is malformed (too short).");
        }

        var nonce = combined.AsSpan(0, NonceSizeBytes);
        var tag = combined.AsSpan(NonceSizeBytes, TagSizeBytes);
        var ciphertext = combined.AsSpan(NonceSizeBytes + TagSizeBytes);
        var plaintextBytes = new byte[ciphertext.Length];

        using (var aesGcm = new AesGcm(_key, TagSizeBytes))
        {
            aesGcm.Decrypt(nonce, ciphertext, tag, plaintextBytes);
        }

        return Encoding.UTF8.GetString(plaintextBytes);
    }
}
