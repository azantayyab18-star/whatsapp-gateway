using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.IntegrationTests;

public static class ApiKeyTestHelper
{
    public static async Task<(HttpClient Client, Guid ApiKeyId)> CreateAuthenticatedClientAsync(
        ApiTestFactory factory, DateTime? expiresAt = null)
    {
        using var scope = factory.Services.CreateScope();
        var apiKeyService = scope.ServiceProvider.GetRequiredService<IApiKeyService>();

        var created = await apiKeyService.CreateAsync(Guid.Empty,
            new CreateApiKeyRequest($"test-{Guid.NewGuid():N}", expiresAt), default);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", created.Value!.PlaintextKey);

        return (client, created.Value.Id);
    }
}
