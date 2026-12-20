using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Infrastructure.Configuration;
using WhatsAppGateway.Infrastructure.Persistence;

namespace WhatsAppGateway.Infrastructure.Security;

public sealed class ApiKeySecretProtector : AesGcmSecretProtector, IApiKeySecretProtector
{
    private readonly AesGcmWebhookSecretProtector _legacy;

    public ApiKeySecretProtector(IOptions<ApiKeySecurityOptions> options, AesGcmWebhookSecretProtector legacy)
        : base(options.Value)
    {
        if (Keys.Any(key => key.All(b => b == key[0]) || legacy.ContainsKeyMaterial(key)))
        {
            throw new InvalidOperationException("Generate independent random API_KEY_ENCRYPTION_KEY material separate from webhook keys.");
        }
        _legacy = legacy;
    }

    private static string Prefix(Guid id) => $"gateway-api-key:{id:N}:";

    public string Protect(Guid id, string secret) => base.Protect(Prefix(id) + secret);

    public string Unprotect(Guid id, string envelope, out bool needsRotation)
    {
        string value;
        try
        {
            value = base.Unprotect(envelope);
            needsRotation = NeedsRotation(envelope);
        }
        catch (CryptographicException)
        {
            // Both rings may use the same ID, so only successful authentication identifies the ring.
            value = _legacy.Unprotect(envelope);
            needsRotation = true;
        }

        var prefix = Prefix(id);
        if (!value.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("API key envelope does not match the requested key.");
        }
        return value[prefix.Length..];
    }
}

public static class ApiKeyEnvelopeRotation
{
    public static async Task<int> RotateAsync(GatewayDbContext db, IApiKeySecretProtector protector)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var keys = await db.ApiKeys.FromSqlRaw(
            """SELECT * FROM "ApiKeys" WHERE "ProtectedKey" IS NOT NULL FOR UPDATE""").ToListAsync();
        var rotated = 0;
        foreach (var key in keys)
        {
            var secret = protector.Unprotect(key.Id, key.ProtectedKey!, out var needsRotation);
            if (!needsRotation) continue;
            key.ProtectedKey = protector.Protect(key.Id, secret);
            rotated++;
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return rotated;
    }
}
