using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Infrastructure.Engine;
using Xunit;

namespace WhatsAppGateway.UnitTests;

// Exercises WhatsMeowEngineClient's failure-translation logic without a
// running engine or Docker — deterministic and fast, per Step 16's "use
// mocks/fakes for provider unit tests." EngineIntegrationTests (in the
// integration test project) covers the real, running-engine round trip.
public class WhatsMeowEngineClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(_respond(request));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Exception _exception;
        public ThrowingHandler(Exception exception) => _exception = exception;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw _exception;
    }

    private static WhatsMeowEngineClient BuildClient(HttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://engine.test") };
        return new WhatsMeowEngineClient(httpClient, NullLogger<WhatsMeowEngineClient>.Instance);
    }

    [Fact]
    public async Task Connection_refused_is_translated_to_engine_unavailable()
    {
        var client = BuildClient(new ThrowingHandler(new HttpRequestException("connection refused")));

        var result = await client.ConnectAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.WhatsAppEngineUnavailable);
        result.Error.HttpStatus.Should().Be(503);
    }

    [Fact]
    public async Task Timeout_is_translated_to_engine_unavailable()
    {
        // HttpClient surfaces its own timeout as a TaskCanceledException not
        // caused by the caller's token — WhatsMeowEngineClient distinguishes
        // this from a genuine caller-side cancellation (see its comment).
        var client = BuildClient(new ThrowingHandler(new TaskCanceledException("timed out")));

        var result = await client.ConnectAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.WhatsAppEngineUnavailable);
    }

    [Fact]
    public async Task A_genuine_caller_cancellation_still_propagates_as_a_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var client = BuildClient(new ThrowingHandler(new TaskCanceledException("cancelled")));

        var act = async () => await client.ConnectAsync(Guid.NewGuid(), cts.Token);

        await act.Should().ThrowAsync<TaskCanceledException>();
    }

    [Fact]
    public async Task Non_success_status_code_is_translated_to_engine_unavailable()
    {
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var result = await client.ConnectAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.WhatsAppEngineUnavailable);
    }

    // --- Phase 8, Step 10: distinguishable engine failures ---

    [Fact]
    public async Task A_404_from_the_engine_is_translated_to_a_distinct_session_not_found_error()
    {
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        var result = await client.ConnectAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.EngineSessionNotFound,
            "the engine has no memory of this instance (e.g. after a restart) — distinct from a transient outage");
    }

    [Fact]
    public async Task A_409_from_the_engine_is_translated_to_a_distinct_not_connected_error()
    {
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)));

        var result = await client.ConnectAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.EngineInstanceNotConnected);
    }

    [Fact]
    public async Task An_unrecognized_4xx_from_the_engine_is_translated_to_a_rejected_request_error()
    {
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)));

        var result = await client.ConnectAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.EngineRequestRejected,
            "resending the identical request to the engine won't change a rejection, so this must not be classified as transient");
    }

    [Fact]
    public async Task Malformed_response_body_is_translated_to_engine_unavailable()
    {
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("this is not json")
        }));

        var result = await client.GetStatusAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.WhatsAppEngineUnavailable);
    }

    [Fact]
    public async Task Successful_status_response_is_parsed_correctly()
    {
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":"Connected","phoneNumber":"923001234567"}""",
                System.Text.Encoding.UTF8, "application/json")
        }));

        var result = await client.GetStatusAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be("Connected");
        result.Value.PhoneNumber.Should().Be("923001234567");
    }

    // --- Phase 7: GetPendingEventsAsync ---

    [Fact]
    public async Task GetPendingEventsAsync_parses_an_empty_array_as_zero_events_not_an_error()
    {
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
        }));

        var result = await client.GetPendingEventsAsync(50, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPendingEventsAsync_parses_events_and_keeps_the_payload_as_raw_json()
    {
        var instanceId = Guid.NewGuid();
        var client = BuildClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $$"""
                [{"id":"evt-1","instanceId":"{{instanceId}}","type":"message.received","payload":{"fromJid":"111@s.whatsapp.net","text":"hi"},"occurredAt":"2026-01-01T00:00:00Z"}]
                """,
                System.Text.Encoding.UTF8, "application/json")
        }));

        var result = await client.GetPendingEventsAsync(50, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().ContainSingle();
        var evt = result.Value![0];
        evt.Id.Should().Be("evt-1");
        evt.InstanceId.Should().Be(instanceId);
        evt.Type.Should().Be("message.received");
        // Left as raw JSON text — EngineEventProcessor is what interprets
        // it, keyed on Type, not this client.
        evt.PayloadJson.Should().Contain("\"fromJid\"").And.Contain("111@s.whatsapp.net");
    }
}
