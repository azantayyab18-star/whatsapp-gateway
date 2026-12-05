using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using WhatsAppGateway.Api.Models;
using WhatsAppGateway.Application.DTOs;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class WebhooksApiTests
{
    private readonly ApiTestFactory _factory;

    public WebhooksApiTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    private record Envelope<T>(bool Success, T? Data);

    private static RegisterWebhookRequest ValidRequest() => new(
        "https://bimbo.example.com/webhook", new[] { "message.received" }, "a-secret-at-least-16-chars");

    [Fact]
    public async Task Create_then_retrieve_a_webhook()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var createResponse = await client.PostAsJsonAsync("/api/v1/webhooks", ValidRequest());
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<Envelope<WebhookDto>>();

        var getResponse = await client.GetAsync($"/api/v1/webhooks/{created!.Data!.Id}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Create_rejects_a_non_https_url_with_400()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.PostAsJsonAsync(
            "/api/v1/webhooks",
            new RegisterWebhookRequest("http://insecure.example.com", new[] { "message.received" }, "a-secret-at-least-16-chars"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SetActive_disables_a_webhook()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var createResponse = await client.PostAsJsonAsync("/api/v1/webhooks", ValidRequest());
        var created = await createResponse.Content.ReadFromJsonAsync<Envelope<WebhookDto>>();

        var patchResponse = await client.PatchAsJsonAsync($"/api/v1/webhooks/{created!.Data!.Id}", new SetActiveRequest(false));

        patchResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var patched = await patchResponse.Content.ReadFromJsonAsync<Envelope<WebhookDto>>();
        patched!.Data!.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Delete_removes_the_webhook()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var createResponse = await client.PostAsJsonAsync("/api/v1/webhooks", ValidRequest());
        var created = await createResponse.Content.ReadFromJsonAsync<Envelope<WebhookDto>>();

        var deleteResponse = await client.DeleteAsync($"/api/v1/webhooks/{created!.Data!.Id}");
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var getResponse = await client.GetAsync($"/api/v1/webhooks/{created.Data.Id}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Webhooks_endpoints_require_authentication()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/webhooks");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
