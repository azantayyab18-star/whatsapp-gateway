using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using WhatsAppGateway.Application.DTOs;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class InstancesApiTests
{
    private readonly ApiTestFactory _factory;

    public InstancesApiTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    private record Envelope<T>(bool Success, T? Data);

    [Fact]
    public async Task Create_then_retrieve_an_instance()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var name = $"test-{Guid.NewGuid():N}";

        var createResponse = await client.PostAsJsonAsync("/api/v1/instances", new CreateInstanceRequest(name));
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<Envelope<InstanceDto>>();

        var getResponse = await client.GetAsync($"/api/v1/instances/{created!.Data!.Id}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetched = await getResponse.Content.ReadFromJsonAsync<Envelope<InstanceDto>>();
        fetched!.Data!.Name.Should().Be(name);
    }

    [Fact]
    public async Task Create_rejects_a_duplicate_name_with_409()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var name = $"test-{Guid.NewGuid():N}";
        await client.PostAsJsonAsync("/api/v1/instances", new CreateInstanceRequest(name));

        var response = await client.PostAsJsonAsync("/api/v1/instances", new CreateInstanceRequest(name));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Create_rejects_invalid_input_with_400()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.PostAsJsonAsync("/api/v1/instances", new CreateInstanceRequest(""));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Get_returns_404_for_a_missing_instance()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);

        var response = await client.GetAsync($"/api/v1/instances/{Guid.NewGuid()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Delete_removes_the_instance()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var createResponse = await client.PostAsJsonAsync(
            "/api/v1/instances", new CreateInstanceRequest($"test-{Guid.NewGuid():N}"));
        var created = await createResponse.Content.ReadFromJsonAsync<Envelope<InstanceDto>>();

        var deleteResponse = await client.DeleteAsync($"/api/v1/instances/{created!.Data!.Id}");
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var getResponse = await client.GetAsync($"/api/v1/instances/{created.Data.Id}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Connect_reports_engine_unavailable_for_a_real_instance()
    {
        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var createResponse = await client.PostAsJsonAsync(
            "/api/v1/instances", new CreateInstanceRequest($"test-{Guid.NewGuid():N}"));
        var created = await createResponse.Content.ReadFromJsonAsync<Envelope<InstanceDto>>();

        var response = await client.PostAsync($"/api/v1/instances/{created!.Data!.Id}/connect", null);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }
}
