using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Infrastructure.Configuration;
using WhatsAppGateway.Infrastructure.Security;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class WebhookSecretProtectorTests
{
    [Fact]
    public void Secrets_can_be_read_before_and_after_key_rotation()
    {
        var v1 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var v2 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var initial = new AesGcmWebhookSecretProtector(Options.Create(new WebhookSecurityOptions { EncryptionKeyBase64 = v1 }));
        var original = initial.Protect("webhook-test-secret");
        Assert.StartsWith("v1:", original);
        var legacy = original[3..];
        Assert.Equal("webhook-test-secret", initial.Unprotect(legacy));

        var rotation = new AesGcmWebhookSecretProtector(Options.Create(new WebhookSecurityOptions
        {
            CurrentKeyId = "v2", EncryptionKeyBase64 = v2, PreviousKeys = { ["v1"] = v1 }, LegacyKeyId = "v1"
        }));
        Assert.Equal(initial.Unprotect(original), rotation.Unprotect(legacy));
        Assert.True(rotation.NeedsRotation(original));
        var rotated = rotation.Protect(rotation.Unprotect(original));
        Assert.StartsWith("v2:", rotated);
        Assert.False(rotation.NeedsRotation(rotated));
        Assert.Equal("webhook-test-secret", rotation.Unprotect(rotated));
    }
}
