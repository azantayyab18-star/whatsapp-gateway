using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using WhatsAppGateway.Application.DTOs;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class ApiKeysApiTests
{
    private readonly ApiTestFactory _factory;

    public ApiKeysApiTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    private record Envelope<T>(bool Success, T? Data);

    [Fact]
    public async Task Create_returns_the_plaintext_key_exactly_once_in_this_response()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.PostAsJsonAsync(
            "/api/v1/api-keys", new CreateApiKeyRequest($"test-{Guid.NewGuid():N}", null));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<Envelope<CreateApiKeyResponse>>();
        body!.Data!.PlaintextKey.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Create_rejects_an_expiry_date_in_the_past_with_400()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.PostAsJsonAsync(
            "/api/v1/api-keys", new CreateApiKeyRequest($"test-{Guid.NewGuid():N}", DateTime.UtcNow.AddDays(-1)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Revoke_then_the_revoked_key_can_no_longer_authenticate()
    {
        var (adminClient, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var createResponse = await adminClient.PostAsJsonAsync(
            "/api/v1/api-keys", new CreateApiKeyRequest($"test-{Guid.NewGuid():N}", null));
        var created = await createResponse.Content.ReadFromJsonAsync<Envelope<CreateApiKeyResponse>>();

        var revokeResponse = await adminClient.PostAsync($"/api/v1/api-keys/{created!.Data!.Id}/revoke", null);
        revokeResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var revokedClient = _factory.CreateClient();
        revokedClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", created.Data.PlaintextKey);
        var authCheck = await revokedClient.GetAsync("/api/v1/instances");

        authCheck.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Revoke_returns_404_for_a_missing_key()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.PostAsync($"/api/v1/api-keys/{Guid.NewGuid()}/revoke", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ApiKeys_endpoints_require_authentication()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/api-keys", new CreateApiKeyRequest("x", null));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
