using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using WhatsAppGateway.Api.Commands;
using WhatsAppGateway.Application.Configuration;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Infrastructure.Security;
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
    public async Task Scoped_keys_can_be_revealed_only_by_the_owner_and_use_two_active_slots_per_instance()
    {
        using var owner = factory.CreateClient();
        using var project = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<WhatsAppGateway.Application.Interfaces.IAuthService>();
        var session = (await auth.RegisterAsync(new RegisterRequest(
            $"{Guid.NewGuid():N}@example.org", "test-password-123", "Developer", null), default)).Value!;
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        var first = await Post<InstanceDto>(owner, "instances", new { name = "first" });
        var second = await Post<InstanceDto>(owner, "instances", new { name = "second" });
        using var thirdInstance = await owner.PostAsJsonAsync("/api/v1/instances", new { name = "third" });
        Assert.Equal(HttpStatusCode.Conflict, thirdInstance.StatusCode);

        var key = await Post<CreateApiKeyResponse>(owner, "api-keys", new { name = "first-key", instanceId = first.Id });
        await Post<CreateApiKeyResponse>(owner, "api-keys", new { name = "second-key", instanceId = first.Id });
        using var thirdKey = await owner.PostAsJsonAsync("/api/v1/api-keys", new { name = "third-key", instanceId = first.Id });
        Assert.Equal(HttpStatusCode.Conflict, thirdKey.StatusCode);
        await Post<CreateApiKeyResponse>(owner, "api-keys", new { name = "other-key", instanceId = second.Id });

        using var revealed = await owner.PostAsJsonAsync($"/api/v1/api-keys/{key.Id}/reveal", new { password = "test-password-123" });
        Assert.Equal(HttpStatusCode.OK, revealed.StatusCode);
        Assert.Contains(key.PlaintextKey, await revealed.Content.ReadAsStringAsync());
        Assert.True(revealed.Headers.CacheControl?.NoStore);
        using var listed = await owner.GetAsync("/api/v1/api-keys");
        Assert.DoesNotContain(key.PlaintextKey, await listed.Content.ReadAsStringAsync());

        project.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
        using var tested = await project.GetAsync("/api/v1/key-test");
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        Assert.Contains(first.Id.ToString(), await tested.Content.ReadAsStringAsync());
        using var ownMessages = await project.GetAsync($"/api/v1/instances/{first.Id}/messages");
        Assert.Equal(HttpStatusCode.OK, ownMessages.StatusCode);
        using var otherMessages = await project.GetAsync($"/api/v1/instances/{second.Id}/messages");
        Assert.Equal(HttpStatusCode.Forbidden, otherMessages.StatusCode);
        using var keyReveal = await project.PostAsJsonAsync($"/api/v1/api-keys/{key.Id}/reveal", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, keyReveal.StatusCode);
    }

    private async Task<AuthResponse> SignInDeveloper(HttpClient client)
    {
        using var scope = factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();
        var session = (await auth.RegisterAsync(new RegisterRequest(
            $"{Guid.NewGuid():N}@example.org", "test-password-123", "Developer", null), default)).Value!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return session;
    }

    [Fact]
    public async Task Legacy_envelopes_reveal_and_rotate_once_even_with_matching_key_ids()
    {
        using var client = factory.CreateClient();
        await SignInDeveloper(client);
        await Post<InstanceDto>(client, "instances", new { name = "legacy" });
        var key = await Post<CreateApiKeyResponse>(client, "api-keys", new { name = "legacy" });
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var hooks = scope.ServiceProvider.GetRequiredService<IWebhookSecretProtector>();
        var protector = scope.ServiceProvider.GetRequiredService<IApiKeySecretProtector>();
        var row = await db.ApiKeys.SingleAsync(k => k.Id == key.Id);
        row.ProtectedKey = hooks.Protect($"gateway-api-key:{key.Id:N}:{key.PlaintextKey}");
        await db.SaveChangesAsync();
        var path = $"api-keys/{key.Id}/reveal";
        var password = new { password = "test-password-123" };
        Assert.Contains(key.PlaintextKey, (await Post<System.Text.Json.JsonElement>(client, path, password)).ToString());
        Assert.Equal(1, await ApiKeyEnvelopeRotation.RotateAsync(db, protector));
        Assert.Equal(0, await ApiKeyEnvelopeRotation.RotateAsync(db, protector));
        Assert.Equal(key.PlaintextKey, protector.Unprotect(key.Id, row.ProtectedKey!, out var stale));
        Assert.False(stale);
        Assert.Contains(key.PlaintextKey, (await Post<System.Text.Json.JsonElement>(client, path, password)).ToString());
    }

    [Fact]
    public async Task Password_failures_consume_owner_limit_and_audit_never_contains_secrets()
    {
        using var client = factory.CreateClient();
        var owner = await SignInDeveloper(client);
        await Post<InstanceDto>(client, "instances", new { name = "audit" });
        var key = await Post<CreateApiKeyResponse>(client, "api-keys", new { name = "audit" });
        var path = $"/api/v1/api-keys/{key.Id}/reveal";
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var envelope = (await db.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == key.Id)).ProtectedKey!;
        foreach (var password in new[] { "", "wrong", "wrong", "wrong" })
        {
            using var denied = await client.PostAsJsonAsync(path, new { password });
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Contains("FORBIDDEN", await denied.Content.ReadAsStringAsync());
        }
        var valid = new { password = "test-password-123" };
        using var success = await client.PostAsJsonAsync(path, valid);
        success.EnsureSuccessStatusCode();
        using var limited = await client.PostAsJsonAsync(path, valid);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Contains("RATE_LIMITED", await limited.Content.ReadAsStringAsync());
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var other = factory.CreateClient();
        await SignInDeveloper(other);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(path, valid)).StatusCode);
        await Post<bool>(client, $"api-keys/{key.Id}/revoke", new { });
        var logs = await db.AuditLogs.Where(a => a.UserId == owner.User.Id && a.Action.StartsWith("api-key.")).ToListAsync();
        Assert.Contains(logs, a => a.Action == "api-key.create");
        Assert.Contains(logs, a => a.Action == "api-key.revoke");
        Assert.Equal(4, logs.Count(a => a.Details!.Contains("outcome=403")));
        Assert.Contains(logs, a => a.Details!.Contains("outcome=200"));
        Assert.Contains(logs, a => a.Details!.Contains("outcome=429"));
        Assert.All(logs, a =>
        {
            Assert.Contains(key.Id.ToString(), a.Details);
            Assert.DoesNotContain(key.PlaintextKey, a.Details);
            Assert.DoesNotContain(envelope, a.Details);
            Assert.DoesNotContain(valid.password, a.Details);
        });
    }

    [Fact]
    public async Task Show_once_disables_reveal_and_preserves_only_existing_envelopes()
    {
        using var client = factory.CreateClient();
        await SignInDeveloper(client);
        await Post<InstanceDto>(client, "instances", new { name = "private" });
        var old = await Post<CreateApiKeyResponse>(client, "api-keys", new { name = "old" });
        var options = factory.Services.GetRequiredService<ApiKeyOptions>();
        using var disabled = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton(options with { AllowReveal = false })));
        using var once = disabled.CreateClient();
        once.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        var key = await Post<CreateApiKeyResponse>(once, "api-keys", new { name = "once" });
        Assert.NotEmpty(key.PlaintextKey);
        var list = await once.GetFromJsonAsync<Envelope<ApiKeyDto[]>>("/api/v1/api-keys");
        Assert.All(list!.Data, k => Assert.False(k.CanReveal));
        using var denied = await once.PostAsJsonAsync($"/api/v1/api-keys/{old.Id}/reveal", new { password = "test-password-123" });
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Contains("KEY_REVEAL_UNAVAILABLE", await denied.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Null((await db.ApiKeys.SingleAsync(k => k.Id == key.Id)).ProtectedKey);
        Assert.NotNull((await db.ApiKeys.SingleAsync(k => k.Id == old.Id)).ProtectedKey);
    }

    private sealed class KeyLookupCounter : DbCommandInterceptor
    {
        private int _count;
        public int Count => _count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"ApiKeys\"") && command.CommandText.Contains("\"KeyPrefix\""))
            {
                Interlocked.Increment(ref _count);
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Send_validates_a_scoped_key_once_and_challenges_missing_or_invalid_credentials()
    {
        using var owner = factory.CreateClient();
        await SignInDeveloper(owner);
        var instance = await Post<InstanceDto>(owner, "instances", new { name = "lookup" });
        var key = await Post<CreateApiKeyResponse>(owner, "api-keys", new { name = "send" });
        var lookups = new KeyLookupCounter();
        using var counted = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.ConfigureDbContext<GatewayDbContext>(
                options => options.AddInterceptors(lookups))));
        using var client = counted.CreateClient();
        var path = $"/api/v1/instances/{instance.Id}/messages/text";
        var request = new SendTextRequest("923001234567", "count", "lookup", DateTimeOffset.UtcNow.AddHours(1));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
        using var sent = await client.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        Assert.Equal(1, lookups.Count);

        foreach (var token in new[] { "invalid.key", null })
        {
            client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
            using var rejected = await client.PostAsJsonAsync(path, request);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            var json = await rejected.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.False(json.GetProperty("success").GetBoolean());
            Assert.Equal("UNAUTHORIZED", json.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(2, lookups.Count);
        }
    }

    [Fact]
    public async Task Scoped_poll_requires_matching_key_instance_and_message()
    {
        using var client = factory.CreateClient();
        await SignInDeveloper(client);
        var first = await Post<InstanceDto>(client, "instances", new { name = "first" });
        var second = await Post<InstanceDto>(client, "instances", new { name = "second" });
        var key = await Post<CreateApiKeyResponse>(client, "api-keys", new { name = "poll", instanceId = first.Id });
        async Task<Guid> Queue(Guid id) =>
            (await Post<SendMessageResponse>(client, $"instances/{id}/messages/text",
                new SendTextRequest("923001234567", "poll", null, DateTimeOffset.UtcNow.AddDays(1)))).MessageId;

        var own = await Queue(first.Id);
        var other = await Queue(second.Id);
        var accountRoute = $"/api/v1/messages/{own}";
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(accountRoute)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
        var route = $"/api/v1/instances/{first.Id}/messages";
        var message = await client.GetFromJsonAsync<Envelope<MessageDto>>($"{route}/{own}");
        Assert.Equal(own, message!.Data.Id);
        Assert.Equal("Queued", message.Data.Status);
        using var crossInstance = await client.GetAsync($"/api/v1/instances/{second.Id}/messages/{other}");
        Assert.Equal(HttpStatusCode.Forbidden, crossInstance.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(accountRoute)).StatusCode);
        using var mismatch = await client.GetAsync($"{route}/{other}");
        Assert.Equal(HttpStatusCode.NotFound, mismatch.StatusCode);
        Assert.Contains("MESSAGE_NOT_FOUND", await mismatch.Content.ReadAsStringAsync());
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

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Account_limits_command_takes_effect_for_existing_sessions(int limit)
    {
        using var client = factory.CreateClient();
        var owner = await SignInDeveloper(client);
        Assert.Equal(2, owner.User.MaxInstances);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        string[] Args(string instances, string messages) =>
            ["set-user-limits", owner.User.Email.ToUpperInvariant(), "--max-instances", instances, "--daily-messages", messages];

        await Assert.ThrowsAsync<ArgumentException>(() => UserLimitsCommand.ExecuteAsync(db, Args("0", "100")));
        await Assert.ThrowsAsync<ArgumentException>(() => UserLimitsCommand.ExecuteAsync(db, Args("5", "-1")));
        Assert.True(await UserLimitsCommand.ExecuteAsync(db, Args(limit.ToString(), "250")));
        Assert.Equal(250, (await db.Users.AsNoTracking().SingleAsync(u => u.Id == owner.User.Id)).DailyMessageLimit);
        for (var i = 0; i < limit; i++)
        {
            await Post<InstanceDto>(client, "instances", new { name = $"device-{i}" });
        }
        using var denied = await client.PostAsJsonAsync("/api/v1/instances", new { name = "extra" });
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Contains("INSTANCE_LIMIT_REACHED", await denied.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Quotas_apply_to_concurrent_creates_and_allow_message_replays()
    {
        using var client = factory.CreateClient();
        var owner = await Register(client);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.Users.Where(u => u.Id == owner.User.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DailyMessageLimit, 1).SetProperty(u => u.MaxInstances, 1));

        var instances = await Task.WhenAll(
            client.PostAsJsonAsync("/api/v1/instances", new { name = "first" }),
            client.PostAsJsonAsync("/api/v1/instances", new { name = "second" }));
        var created = Assert.Single(instances, r => r.StatusCode == HttpStatusCode.Created);
        var limited = Assert.Single(instances, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains("INSTANCE_LIMIT_REACHED", await limited.Content.ReadAsStringAsync());
        var instance = (await created.Content.ReadFromJsonAsync<Envelope<InstanceDto>>())!.Data;

        var path = $"instances/{instance.Id}/messages/text";
        var request = new SendTextRequest("923001234567", "scheduled", "original", DateTimeOffset.UtcNow.AddHours(1));
        var message = await Post<SendMessageResponse>(client, path, request);
        Assert.Equal(message.MessageId, (await Post<SendMessageResponse>(client, path, request)).MessageId);
        using var denied = await client.PostAsJsonAsync($"/api/v1/instances/{instance.Id}/messages/media",
            new { to = "923001234567", mediaUrl = "https://example.org/image.jpg", scheduledAt = request.ScheduledAt });
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Contains("RATE_LIMITED", await denied.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Reusing_a_rotated_refresh_token_revokes_other_sessions()
    {
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<WhatsAppGateway.Application.Interfaces.IAuthService>();
        var email = $"{Guid.NewGuid():N}@example.org";
        var first = (await auth.RegisterAsync(new RegisterRequest(email, "test-password-123", "Developer", null), default)).Value!;
        var other = await Post<AuthResponse>(client, "auth/login", new LoginRequest(email, "test-password-123"));
        var rotated = await Post<AuthResponse>(client, "auth/refresh", new RefreshTokenRequest(first.RefreshToken));

        foreach (var token in new[] { first.RefreshToken, rotated.RefreshToken, other.RefreshToken })
        {
            using var rejected = await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(token));
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            Assert.Contains("INVALID_REFRESH_TOKEN", await rejected.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Bearer_validation_rejects_inactive_accounts()
    {
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<WhatsAppGateway.Application.Interfaces.IAuthService>();
        var session = (await auth.RegisterAsync(new RegisterRequest(
            $"{Guid.NewGuid():N}@example.org", "test-password-123", "Developer", null), default)).Value!;
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.Users.Where(u => u.Id == session.User.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var response = await client.GetAsync("/api/v1/instances");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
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
