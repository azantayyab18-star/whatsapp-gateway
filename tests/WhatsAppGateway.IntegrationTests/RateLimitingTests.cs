using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(ApiTestCollection))]
public class RateLimitingTests(ApiTestFactory factory)
{
    [Fact]
    public async Task Login_and_refresh_share_a_limit_for_each_client_ip()
    {
        async Task<Microsoft.AspNetCore.Http.HttpContext> Send(string route, string ip) =>
            await factory.Server.SendAsync(context =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                context.Request.Method = "POST";
                context.Request.Path = "/api/v1/auth/" + route;
            });

        for (var i = 0; i < 10; i++)
        {
            var accepted = await Send(i % 2 == 0 ? "login" : "refresh", "192.0.2.1");
            Assert.NotEqual(429, accepted.Response.StatusCode);
        }
        var denied = await Send("refresh", "192.0.2.1");
        Assert.Equal(429, denied.Response.StatusCode);
        Assert.True(int.Parse(denied.Response.Headers.RetryAfter.ToString()) > 0);
        Assert.NotEqual(429, (await Send("login", "192.0.2.2")).Response.StatusCode);
    }

    [Theory]
    [InlineData("172.18.0.4", true)]
    [InlineData("203.0.113.4", false)]
    public async Task Forwarded_addresses_partition_limits_only_for_trusted_proxies(string proxy, bool trusted)
    {
        async Task<int> Send(string forwarded)
        {
            var response = await factory.Server.SendAsync(context =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(proxy);
                context.Request.Method = "POST";
                context.Request.Path = "/api/v1/auth/register";
                context.Request.Headers["X-Forwarded-For"] = forwarded;
                context.Request.Headers["X-Forwarded-Proto"] = "https";
            });
            return response.Response.StatusCode;
        }

        for (var i = 0; i < 5; i++)
        {
            Assert.NotEqual(429, await Send("198.51.100.11"));
        }
        Assert.Equal(429, await Send("198.51.100.11"));
        Assert.Equal(!trusted, await Send("198.51.100.12") == 429);
    }

    [Fact]
    public async Task Message_limit_uses_the_account_across_keys_and_tokens()
    {
        using var scope = factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();
        var keys = scope.ServiceProvider.GetRequiredService<IApiKeyService>();

        async Task<AuthResponse> Register() =>
            (await auth.RegisterAsync(new RegisterRequest(
                $"{Guid.NewGuid():N}@example.org", "test-password-123", "Developer", null), default)).Value!;

        var owner = await Register();
        var other = await Register();
        var firstKey = (await keys.CreateAsync(owner.User.Id, new CreateApiKeyRequest("First", null), default)).Value!;
        var secondKey = (await keys.CreateAsync(owner.User.Id, new CreateApiKeyRequest("Second", null), default)).Value!;
        var otherKey = (await keys.CreateAsync(other.User.Id, new CreateApiKeyRequest("Other", null), default)).Value!;
        using var client = factory.CreateClient();
        var path = $"/api/v1/instances/{Guid.NewGuid()}/messages/text";
        Task<HttpResponseMessage> Send(string token)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client.PostAsJsonAsync(path, new SendTextRequest("923001234567", "quota"));
        }

        for (var i = 0; i < 30; i++)
        {
            using var accepted = await Send(firstKey.PlaintextKey);
            Assert.Equal(HttpStatusCode.NotFound, accepted.StatusCode);
        }
        using var denied = await Send(secondKey.PlaintextKey);
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Contains("RATE_LIMITED", await denied.Content.ReadAsStringAsync());
        Assert.True(denied.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var deniedJwt = await Send(owner.AccessToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, deniedJwt.StatusCode);
        using var allowed = await Send(otherKey.PlaintextKey);
        Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
    }
}
