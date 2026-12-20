using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Infrastructure.Configuration;

namespace WhatsAppGateway.Infrastructure.Security;

public class AesGcmWebhookSecretProtector(IOptions<WebhookSecurityOptions> options)
    : AesGcmSecretProtector(options.Value), IWebhookSecretProtector;

public abstract class AesGcmSecretProtector
{
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;

    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    private readonly string _currentKeyId;
    private readonly string _legacyKeyId;

    protected AesGcmSecretProtector(EncryptionOptions options)
    {
        _currentKeyId = options.CurrentKeyId;
        _legacyKeyId = options.LegacyKeyId ?? _currentKeyId;
        foreach (var (id, value) in options.PreviousKeys)
        {
            AddKey(id, value);
        }
        AddKey(_currentKeyId, options.EncryptionKeyBase64);
        if (!_keys.ContainsKey(_legacyKeyId))
        {
            throw new InvalidOperationException("LegacyKeyId must identify a configured key.");
        }
    }

    private void AddKey(string id, string? value)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 32 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
        {
            throw new InvalidOperationException("Encryption key IDs must be 1–32 letters, digits, dashes, or underscores.");
        }

        var key = new byte[32];
        if (value is null || !Convert.TryFromBase64String(value, key, out var written) || written != key.Length)
        {
            throw new InvalidOperationException("Encryption keys must be base64-encoded 32-byte values.");
        }

        if (!_keys.TryAdd(id, key))
        {
            throw new InvalidOperationException("Encryption key IDs must be unique.");
        }
    }

    protected IEnumerable<byte[]> Keys => _keys.Values;

    internal bool ContainsKeyMaterial(byte[] candidate) =>
        Keys.Any(key => CryptographicOperations.FixedTimeEquals(key, candidate));

    public bool NeedsRotation(string protectedSecret) =>
        !protectedSecret.StartsWith(_currentKeyId + ":", StringComparison.Ordinal);

    public string Protect(string plaintextSecret)
    {
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintextSecret);
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSizeBytes];

        using (var aesGcm = new AesGcm(_keys[_currentKeyId], TagSizeBytes))
        {
            aesGcm.Encrypt(nonce, plaintextBytes, ciphertext, tag);
        }

        var combined = new byte[NonceSizeBytes + TagSizeBytes + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, NonceSizeBytes);
        Buffer.BlockCopy(tag, 0, combined, NonceSizeBytes, TagSizeBytes);
        Buffer.BlockCopy(ciphertext, 0, combined, NonceSizeBytes + TagSizeBytes, ciphertext.Length);

        return _currentKeyId + ":" + Convert.ToBase64String(combined);
    }

    public string Unprotect(string protectedSecret)
    {
        var separator = protectedSecret.IndexOf(':');
        var keyId = separator < 0 ? _legacyKeyId : protectedSecret[..separator];
        if (!_keys.TryGetValue(keyId, out var key))
        {
            throw new CryptographicException("Unknown encryption key ID.");
        }
        var combined = Convert.FromBase64String(protectedSecret[(separator + 1)..]);
        if (combined.Length < NonceSizeBytes + TagSizeBytes)
        {
            throw new CryptographicException("Stored secret is malformed (too short).");
        }

        var nonce = combined.AsSpan(0, NonceSizeBytes);
        var tag = combined.AsSpan(NonceSizeBytes, TagSizeBytes);
        var ciphertext = combined.AsSpan(NonceSizeBytes + TagSizeBytes);
        var plaintextBytes = new byte[ciphertext.Length];

        using (var aesGcm = new AesGcm(key, TagSizeBytes))
        {
            aesGcm.Decrypt(nonce, ciphertext, tag, plaintextBytes);
        }

        return Encoding.UTF8.GetString(plaintextBytes);
    }
}
