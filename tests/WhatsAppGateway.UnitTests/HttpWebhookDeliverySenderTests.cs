using System.Security.Cryptography;
using System.Text;
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using WhatsAppGateway.Infrastructure.Webhooks;
using Xunit;

namespace WhatsAppGateway.UnitTests;

// Phase 7, Step 5-7 — exercises HttpWebhookDeliverySender's signing and
// retry-classification logic with a fake HttpMessageHandler, no real
// network. Deliveries to a literal private/loopback IP are used for the
// SSRF-guard tests specifically because that path never needs DNS
// (IPAddress.TryParse succeeds immediately) — it's exercisable
// deterministically offline, unlike the hostname-resolution path, which
// EngineIntegrationTests-style Testcontainers coverage would be the
// better place for.
public class HttpWebhookDeliverySenderTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return _respond(request);
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Exception _exception;
        public ThrowingHandler(Exception exception) => _exception = exception;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw _exception;
    }

    private static HttpWebhookDeliverySender BuildSender(HttpMessageHandler handler) =>
        new(new HttpClient(handler), NullLogger<HttpWebhookDeliverySender>.Instance);

    [Fact]
    public async Task SendAsync_signs_the_payload_and_sets_the_expected_headers()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var sender = BuildSender(handler);

        await sender.SendAsync("https://8.8.8.8/hook", "s3cr3t-at-least-16-chars", "delivery-1", "message.received", "{\"a\":1}", default);

        handler.LastRequestBody.Should().Be("{\"a\":1}");
        handler.LastRequest!.Headers.GetValues("X-Webhook-Event").Should().ContainSingle().Which.Should().Be("message.received");
        handler.LastRequest.Headers.GetValues("X-Webhook-Delivery").Should().ContainSingle().Which.Should().Be("delivery-1");
        var signature = handler.LastRequest.Headers.GetValues("X-Webhook-Signature").Should().ContainSingle().Subject;
        var timestamp = handler.LastRequest.Headers.GetValues("X-Webhook-Timestamp").Single();
        var sentAt = DateTimeOffset.FromUnixTimeSeconds(long.Parse(timestamp));
        Assert.InRange(sentAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);
        string Expected(string body) => "sha256=" + Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("s3cr3t-at-least-16-chars"), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        Assert.Equal(Expected(timestamp + "." + handler.LastRequestBody), signature);
        Assert.Equal(Expected(handler.LastRequestBody!), handler.LastRequest.Headers.GetValues("X-Webhook-Signature-Legacy").Single());
        signature.Length.Should().Be("sha256=".Length + 64, "HMAC-SHA256 hex-encoded is 64 chars");
    }

    [Fact]
    public async Task SendAsync_a_2xx_response_is_success()
    {
        var sender = BuildSender(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));

        var result = await sender.SendAsync("https://8.8.8.8/hook", "secret-at-least-16-chars", "d1", "e", "{}", default);

        result.Success.Should().BeTrue();
        result.HttpStatus.Should().Be(200);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]   // 408
    [InlineData(HttpStatusCode.TooManyRequests)]  // 429
    [InlineData(HttpStatusCode.InternalServerError)] // 500
    [InlineData(HttpStatusCode.ServiceUnavailable)]  // 503
    public async Task SendAsync_classifies_408_429_and_5xx_as_transient(HttpStatusCode status)
    {
        var sender = BuildSender(new FakeHandler(_ => new HttpResponseMessage(status)));

        var result = await sender.SendAsync("https://8.8.8.8/hook", "secret-at-least-16-chars", "d1", "e", "{}", default);

        result.Success.Should().BeFalse();
        result.IsTransient.Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]    // 400
    [InlineData(HttpStatusCode.Unauthorized)]  // 401
    [InlineData(HttpStatusCode.NotFound)]      // 404
    public async Task SendAsync_classifies_other_4xx_as_permanent(HttpStatusCode status)
    {
        var sender = BuildSender(new FakeHandler(_ => new HttpResponseMessage(status)));

        var result = await sender.SendAsync("https://8.8.8.8/hook", "secret-at-least-16-chars", "d1", "e", "{}", default);

        result.Success.Should().BeFalse();
        result.IsTransient.Should().BeFalse("resending the identical payload to a subscriber that rejected it this way won't change the outcome");
    }

    [Fact]
    public async Task SendAsync_a_connection_failure_is_transient()
    {
        var sender = BuildSender(new ThrowingHandler(new HttpRequestException("connection refused")));

        var result = await sender.SendAsync("https://8.8.8.8/hook", "secret-at-least-16-chars", "d1", "e", "{}", default);

        result.Success.Should().BeFalse();
        result.IsTransient.Should().BeTrue();
    }

    [Fact]
    public async Task SendAsync_a_timeout_is_transient()
    {
        var sender = BuildSender(new ThrowingHandler(new TaskCanceledException("timed out")));

        var result = await sender.SendAsync("https://8.8.8.8/hook", "secret-at-least-16-chars", "d1", "e", "{}", default);

        result.Success.Should().BeFalse();
        result.IsTransient.Should().BeTrue();
    }

    // --- Phase 7, Step 20: SSRF guard ---

    [Theory]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://10.0.0.5/hook")]
    public async Task SendAsync_refuses_to_dial_a_literal_private_or_loopback_address(string url)
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var sender = BuildSender(handler);

        var result = await sender.SendAsync(url, "secret-at-least-16-chars", "d1", "e", "{}", default);

        result.Success.Should().BeFalse();
        result.IsTransient.Should().BeFalse("this will never succeed no matter how many times it's retried");
        handler.LastRequest.Should().BeNull("the disallowed target must be rejected before ever dialing out");
    }

    [Fact]
    public async Task SendAsync_allows_a_literal_public_address()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var sender = BuildSender(handler);

        var result = await sender.SendAsync("https://8.8.8.8/hook", "secret-at-least-16-chars", "d1", "e", "{}", default);

        result.Success.Should().BeTrue();
        handler.LastRequest.Should().NotBeNull();
    }
}
