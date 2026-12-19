using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class AuditLogsApiTests
{
    private readonly ApiTestFactory _factory;

    public AuditLogsApiTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    private record Envelope<T>(bool Success, T? Data);

    [Fact]
    public async Task GetRecent_includes_a_seeded_entry()
    {
        string action;
        using (var scope = _factory.Services.CreateScope())
        {
            var auditLogService = scope.ServiceProvider.GetRequiredService<IAuditLogService>();
            action = $"test.action.{Guid.NewGuid():N}";
            await auditLogService.RecordAsync(Guid.Empty, new RecordAuditEntryRequest(action, "test", null), default);
        }

        var (client, _) = await ApiKeyTestHelper.CreateAuthenticatedClientAsync(_factory);
        var response = await client.GetAsync("/api/v1/audit-logs?take=100");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<Envelope<List<AuditLogDto>>>();
        body!.Data.Should().Contain(a => a.Action == action);
    }

    [Fact]
    public async Task AuditLogs_endpoint_requires_authentication()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/audit-logs");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
