using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Infrastructure.Configuration;
using WhatsAppGateway.Infrastructure.Security;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class ApiKeySecretProtectorTests
{
    private static string RandomKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void Rejects_missing_invalid_placeholder_and_shared_material_across_rings()
    {
        var current = RandomKey();
        var old = RandomKey();
        var hooks = new AesGcmWebhookSecretProtector(Options.Create(new WebhookSecurityOptions
        {
            EncryptionKeyBase64 = current, PreviousKeys = { ["old"] = old }
        }));
        foreach (var key in new[] { null, "replace-with-openssl-rand-base64-32", "abc!", "AQID",
                     Convert.ToBase64String(new byte[32]), current, " " + old })
        {
            Assert.Throws<InvalidOperationException>(() =>
                new ApiKeySecretProtector(Options.Create(new ApiKeySecurityOptions { EncryptionKeyBase64 = key }), hooks));
        }
    }

    [Fact]
    public void Reads_previous_api_keys_and_rejects_substitution()
    {
        var hooks = new AesGcmWebhookSecretProtector(Options.Create(new WebhookSecurityOptions { EncryptionKeyBase64 = RandomKey() }));
        var first = RandomKey();
        var original = new ApiKeySecretProtector(Options.Create(new ApiKeySecurityOptions { EncryptionKeyBase64 = first }), hooks);
        var current = new ApiKeySecretProtector(Options.Create(new ApiKeySecurityOptions
        {
            EncryptionKeyBase64 = RandomKey(), CurrentKeyId = "v2", PreviousKeys = { ["v1"] = first }
        }), hooks);
        var id = Guid.NewGuid();
        var envelope = original.Protect(id, "test");
        Assert.Equal("test", current.Unprotect(id, envelope, out var rotate));
        Assert.True(rotate);
        Assert.Throws<CryptographicException>(() => current.Unprotect(Guid.NewGuid(), envelope, out _));
        Assert.ThrowsAny<CryptographicException>(() => hooks.Unprotect(envelope));
    }
}
