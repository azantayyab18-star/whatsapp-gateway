using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class WebhookDeliveriesApiTests
{
    private readonly ApiTestFactory _factory;

    public WebhookDeliveriesApiTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    private record Envelope<T>(bool Success, T? Data);

    private async Task<Guid> SeedRetryableDeliveryAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var webhookService = scope.ServiceProvider.GetRequiredService<IWebhookService>();
        var deliveryService = scope.ServiceProvider.GetRequiredService<IWebhookDeliveryService>();

        var webhook = await webhookService.RegisterAsync(Guid.Empty,
            new RegisterWebhookRequest(
                "https://bimbo.example.com/webhook", new[] { "message.received" }, "a-secret-at-least-16-chars"),
            default);

        await webhookService.DispatchEventAsync(Guid.Empty, "message.received", "some-instance", new { orderId = 1 }, default);

        var retryable = await deliveryService.GetRetryableAsync(Guid.Empty, 100, default);
        return retryable.Value!.First(d => d.WebhookId == webhook.Value!.Id).Id;
    }

    [Fact]
    public async Task Get_returns_the_seeded_delivery()
    {
        var deliveryId = await SeedRetryableDeliveryAsync();
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.GetAsync($"/api/v1/webhook-deliveries/{deliveryId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<Envelope<WebhookDeliveryDto>>();
        body!.Data!.Id.Should().Be(deliveryId);
    }

    [Fact]
    public async Task Get_returns_404_for_a_missing_delivery()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.GetAsync($"/api/v1/webhook-deliveries/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ListRetryable_includes_the_seeded_delivery()
    {
        var deliveryId = await SeedRetryableDeliveryAsync();
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.GetAsync("/api/v1/webhook-deliveries/retryable");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<Envelope<List<WebhookDeliveryDto>>>();
        body!.Data.Should().Contain(d => d.Id == deliveryId);
    }

    [Fact]
    public async Task WebhookDeliveries_endpoints_require_authentication()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/webhook-deliveries/retryable");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
