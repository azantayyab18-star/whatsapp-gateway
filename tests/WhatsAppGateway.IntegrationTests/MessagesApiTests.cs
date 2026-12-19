using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Infrastructure.Persistence;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using WhatsAppGateway.Application.DTOs;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class MessagesApiTests
{
    private readonly ApiTestFactory _factory;

    public MessagesApiTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    private record Envelope<T>(bool Success, T? Data);

    private async Task<Guid> CreateInstanceAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/instances", new CreateInstanceRequest($"test-{Guid.NewGuid():N}"));
        var created = await response.Content.ReadFromJsonAsync<Envelope<InstanceDto>>();
        return created!.Data!.Id;
    }

    [Fact]
    public async Task SendText_on_a_disconnected_instance_returns_400()
    {
        // A freshly created instance starts in Created status, not
        // Connected — this is the real, expected outcome, not a stub.
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var instanceId = await CreateInstanceAsync(client);

        var response = await client.PostAsJsonAsync(
            $"/api/v1/instances/{instanceId}/messages/text", new SendTextRequest("923001234567", "hello"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SendText_for_a_missing_instance_returns_404()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.PostAsJsonAsync(
            $"/api/v1/instances/{Guid.NewGuid()}/messages/text", new SendTextRequest("923001234567", "hello"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SendText_rejects_an_invalid_phone_number_with_400()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var instanceId = await CreateInstanceAsync(client);

        var response = await client.PostAsJsonAsync(
            $"/api/v1/instances/{instanceId}/messages/text", new SendTextRequest("not-a-phone", "hello"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Get_returns_404_for_a_missing_message()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.GetAsync($"/api/v1/messages/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ListByInstance_returns_200_for_an_instance_with_no_messages()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var instanceId = await CreateInstanceAsync(client);

        var response = await client.GetAsync($"/api/v1/instances/{instanceId}/messages");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<Envelope<List<MessageDto>>>();
        body!.Data.Should().BeEmpty();
    }
    [Theory]
    [InlineData(-1, -1, 1)]
    [InlineData(-1, 0, 1)]
    [InlineData(-1, 100000, 200)]
    public async Task ListByInstance_clamps_skip_and_take(int skip, int take, int expected)
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var instanceId = await CreateInstanceAsync(client);
        db.Messages.AddRange(Enumerable.Range(0, 201).Select(i => new Message
        {
            InstanceId = instanceId, RemoteJid = "923001234567", Body = $"Message {i}"
        }));
        await db.SaveChangesAsync();

        using var response = await client.GetAsync($"/api/v1/instances/{instanceId}/messages?skip={skip}&take={take}");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<Envelope<List<MessageDto>>>();
        Assert.Equal(expected, body!.Data!.Count);
    }

}
