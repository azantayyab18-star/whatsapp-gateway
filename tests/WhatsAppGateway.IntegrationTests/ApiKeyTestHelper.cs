using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.IntegrationTests;

// ApiKeysController.Create is itself behind [Authorize] (see its file for
// why), so tests can't obtain their first key through the real HTTP
// pipeline — there is currently no bootstrap route (a real, flagged gap;
// see the Phase 5 report). Resolving IApiKeyService directly from the
// factory's DI container is test *setup* (arrange phase) only; the actual
// behavior every test exercises still goes through real HTTP.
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
