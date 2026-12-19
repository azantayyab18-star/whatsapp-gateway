using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Infrastructure.Persistence;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class WorkspaceTests(ApiTestFactory factory)
{
    private record Envelope<T>(T Data);

    private static async Task<T> Post<T>(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/" + path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Envelope<T>>())!.Data;
    }

    private static async Task<AuthResponse> Register(HttpClient client)
    {
        var session = await Post<AuthResponse>(client, "auth/register", new
        {
            email = $"{Guid.NewGuid():N}@example.org", password = "test-password-123",
            displayName = "Developer", isAdmin = true
        });
        Assert.False(session.User.IsAdmin);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return session;
    }

    [Fact]
    public async Task Scheduled_message_is_owned_by_key_holder_and_claimed_only_when_due()
    {
        using var first = factory.CreateClient();
        using var other = factory.CreateClient();
        var owner = await Register(first);
        await Register(other);
        var instance = await Post<InstanceDto>(first, "instances", new { name = "testing" });
        var key = await Post<CreateApiKeyResponse>(first, "api-keys", new { name = "project" });
        first.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
        var due = DateTimeOffset.UtcNow.AddHours(1);
        var path = $"instances/{instance.Id}/messages/text";
        var request = new SendTextRequest("923001234567", "scheduled", "test-1", due);
        var queued = await Post<SendMessageResponse>(first, path, request);
        Assert.Equal("Queued", queued.Status);
        Assert.Equal(queued.MessageId, (await Post<SendMessageResponse>(first, path, request)).MessageId);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync("/api/v1/" + path, request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/messages/{queued.MessageId}")).StatusCode);
        using var scope = factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IMessageRepository>();
        var lease = TimeSpan.FromMinutes(1);
        Assert.DoesNotContain(await repo.ClaimDueForRetryAsync(due.UtcDateTime.AddSeconds(-1), 50, "early", lease, default),
            m => m.Id == queued.MessageId);
        Assert.Contains(await repo.ClaimDueForRetryAsync(due.UtcDateTime, 50, "due", lease, default),
            m => m.Id == queued.MessageId && m.UserId == owner.User.Id);
    }

    [Fact]
    public async Task Admin_and_developer_use_same_login_and_only_admin_can_list_accounts()
    {
        using var client = factory.CreateClient();
        var session = await Register(client);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/admin/users")).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.Users.Where(u => u.Id == session.User.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsAdmin, true));
        var admin = await Post<AuthResponse>(client, "auth/login", new LoginRequest(session.User.Email, "test-password-123"));
        Assert.True(admin.User.IsAdmin);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/admin/users")).StatusCode);
    }
}
