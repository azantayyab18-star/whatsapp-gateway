using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Infrastructure.Persistence;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class AuthenticationTests
{
    private readonly ApiTestFactory _factory;

    public AuthenticationTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Protected_endpoint_without_a_header_is_rejected()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/instances");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Protected_endpoint_with_a_garbage_key_is_rejected()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-real-key");

        var response = await client.GetAsync("/api/v1/instances");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Protected_endpoint_with_a_valid_key_is_accepted()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.GetAsync("/api/v1/instances");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Revoked_key_is_rejected()
    {
        var (client, apiKeyId) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        using (var scope = _factory.Services.CreateScope())
        {
            var apiKeyService = scope.ServiceProvider.GetRequiredService<IApiKeyService>();
            await apiKeyService.RevokeAsync(Guid.Empty, apiKeyId, default);
        }

        var response = await client.GetAsync("/api/v1/instances");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Expired_key_is_rejected()
    {
        // CreateApiKeyRequestValidator correctly rejects an expiry date in
        // the past at creation time, so an already-expired key can't be
        // created through the real service — this simulates time having
        // passed by editing the persisted row directly via GatewayDbContext
        // (test setup/arrange only). The actual behavior under test — does
        // the real authentication pipeline reject this key — still goes
        // through a genuine HTTP request below.
        var (client, apiKeyId) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(
            _factory, expiresAt: DateTime.UtcNow.AddMinutes(5));

        using (var scope = _factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var key = await context.ApiKeys.FindAsync(apiKeyId);
            key!.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await context.SaveChangesAsync();
        }

        var response = await client.GetAsync("/api/v1/instances");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Health_endpoint_remains_public()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
