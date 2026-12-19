using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;
using Xunit;

namespace WhatsAppGateway.UnitTests;

// Phase 7, Step 12 — EngineEventProcessor is what turns engine-reported
// events into durable state: a persisted Message first, a dispatched
// webhook event second (never the other way around — see the class's own
// doc comment on why that order matters).
public class EngineEventProcessorTests
{
    private readonly Mock<IWhatsAppEngine> _engine = new();
    private readonly Mock<IInstanceRepository> _instances = new();
    private readonly Mock<IMessageRepository> _messages = new();
    private readonly Mock<IWebhookService> _webhooks = new();
    private readonly EngineEventProcessor _processor;

    public EngineEventProcessorTests()
    {
        _instances.Setup(i => i.GetUserIdByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Empty);
        var transaction = new Mock<IEngineEventTransaction>();
        transaction.Setup(t => t.ExecuteAsync(It.IsAny<Func<Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<Task> persist, CancellationToken _) => persist());
        _processor = new EngineEventProcessor(
            _engine.Object, _instances.Object, _messages.Object, _webhooks.Object, NullLogger<EngineEventProcessor>.Instance, new EngineEventFailures(), transaction.Object);
    }

    private static EngineEvent IncomingMessageEvent(Guid instanceId, string messageId, string fromJid = "222@s.whatsapp.net", string text = "hi") =>
        new("evt-1", instanceId, "message.received",
            $$"""{"messageId":"{{messageId}}","fromJid":"{{fromJid}}","text":"{{text}}","type":"Text"}""",
            DateTime.UtcNow);

    [Fact]
    public async Task ProcessPendingEventsAsync_persists_the_message_before_dispatching_the_webhook()
    {
        var instance = new Instance { Name = "inst" };
        var evt = IncomingMessageEvent(instance.Id, "SIM-1");

        _engine.Setup(e => e.GetPendingEventsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Success(new List<EngineEvent> { evt }));
        _instances.Setup(i => i.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _messages.Setup(m => m.GetByExternalMessageIdAsync(Guid.Empty, instance.Id, "SIM-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Message?)null);

        var callOrder = new List<string>();
        _messages.Setup(m => m.AddAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()))
            .Callback(() => callOrder.Add("persist"))
            .Returns(Task.CompletedTask);
        _webhooks.Setup(w => w.DispatchEventAsync(Guid.Empty,
                "message.received", instance.Id.ToString(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback(() => callOrder.Add("dispatch"))
            .Returns(Task.CompletedTask);

        var processed = await _processor.ProcessPendingEventsAsync(10, default);

        processed.Should().Be(1);
        callOrder.Should().Equal("persist", "dispatch");
        _messages.Verify(m => m.AddAsync(Guid.Empty,
            It.Is<Message>(msg =>
                msg.InstanceId == instance.Id &&
                msg.RemoteJid == "222@s.whatsapp.net" &&
                msg.Direction == MessageDirection.Inbound &&
                msg.ExternalMessageId == "SIM-1" &&
                msg.Body == "hi"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessPendingEventsAsync_discards_an_event_for_an_unknown_instance()
    {
        var evt = IncomingMessageEvent(Guid.NewGuid(), "SIM-1");
        _engine.Setup(e => e.GetPendingEventsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Success(new List<EngineEvent> { evt }));
        _instances.Setup(i => i.GetByIdAsync(Guid.Empty, evt.InstanceId, It.IsAny<CancellationToken>())).ReturnsAsync((Instance?)null);

        var processed = await _processor.ProcessPendingEventsAsync(10, default);

        // Counted as "processed" (the event was handled — deliberately
        // discarded — not silently dropped without accounting for it), but
        // no message written and no webhook fired for data that can't be
        // attributed to a real instance.
        processed.Should().Be(1);
        _messages.Verify(m => m.AddAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
        _webhooks.Verify(w => w.DispatchEventAsync(Guid.Empty,
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessPendingEventsAsync_is_idempotent_for_a_duplicate_external_message_id()
    {
        var instance = new Instance { Name = "inst" };
        var evt = IncomingMessageEvent(instance.Id, "SIM-1");

        _engine.Setup(e => e.GetPendingEventsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Success(new List<EngineEvent> { evt }));
        _instances.Setup(i => i.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        // Already persisted from an earlier poll/attempt.
        _messages.Setup(m => m.GetByExternalMessageIdAsync(Guid.Empty, instance.Id, "SIM-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Message { InstanceId = instance.Id, ExternalMessageId = "SIM-1" });

        var processed = await _processor.ProcessPendingEventsAsync(10, default);

        processed.Should().Be(1);
        _messages.Verify(m => m.AddAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
        _webhooks.Verify(w => w.DispatchEventAsync(Guid.Empty,
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessPendingEventsAsync_discards_a_malformed_payload_without_throwing()
    {
        var instance = new Instance { Name = "inst" };
        var evt = new EngineEvent("evt-1", instance.Id, "message.received", "{not-valid-json", DateTime.UtcNow);

        _engine.Setup(e => e.GetPendingEventsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Success(new List<EngineEvent> { evt }));
        _instances.Setup(i => i.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);

        var processed = await _processor.ProcessPendingEventsAsync(10, default);

        processed.Should().Be(1, "the malformed event was still handled — deliberately discarded, not silently lost or crashed on");
        _messages.Verify(m => m.AddAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessPendingEventsAsync_ignores_an_unsupported_event_type()
    {
        var instance = new Instance { Name = "inst" };
        var evt = new EngineEvent("evt-1", instance.Id, "some.future.event", "{}", DateTime.UtcNow);

        _engine.Setup(e => e.GetPendingEventsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Success(new List<EngineEvent> { evt }));
        _instances.Setup(i => i.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);

        var processed = await _processor.ProcessPendingEventsAsync(10, default);

        processed.Should().Be(1);
        _messages.Verify(m => m.AddAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessPendingEventsAsync_one_bad_event_does_not_stop_the_rest_of_the_batch()
    {
        var instance = new Instance { Name = "inst" };
        var badEvent = new EngineEvent("evt-1", instance.Id, "message.received", "{not-valid-json", DateTime.UtcNow);
        var goodEvent = IncomingMessageEvent(instance.Id, "SIM-2") with { Id = "evt-good" };

        _engine.Setup(e => e.GetPendingEventsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Success(new List<EngineEvent> { badEvent, goodEvent }));
        _instances.Setup(i => i.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _messages.Setup(m => m.GetByExternalMessageIdAsync(Guid.Empty, instance.Id, "SIM-2", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Message?)null);

        var processed = await _processor.ProcessPendingEventsAsync(10, default);

        processed.Should().Be(2);
        _engine.Verify(e => e.AckEventsAsync(goodEvent.Id, default), Times.Once);
        _messages.Verify(m => m.AddAsync(Guid.Empty,
            It.Is<Message>(msg => msg.ExternalMessageId == "SIM-2"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Failed_head_event_is_retried_before_being_acknowledged_as_poison()
    {
        var failed = IncomingMessageEvent(Guid.NewGuid(), "failed");
        var next = IncomingMessageEvent(Guid.NewGuid(), "next") with { Id = "evt-next" };
        _engine.Setup(e => e.GetPendingEventsAsync(10, default))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Success(new[] { failed, next }));
        _instances.Setup(i => i.GetUserIdByIdAsync(failed.InstanceId, default))
            .ThrowsAsync(new InvalidOperationException("temporary database error"));

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(0, await _processor.ProcessPendingEventsAsync(10, default));
        }
        _engine.Verify(e => e.AckEventsAsync(It.IsAny<string>(), default), Times.Never);

        await _processor.ProcessPendingEventsAsync(10, default);
        _engine.Verify(e => e.AckEventsAsync(failed.Id, default), Times.Once);
        _instances.Verify(i => i.GetUserIdByIdAsync(next.InstanceId, default), Times.Never);
    }

    [Fact]
    public async Task ProcessPendingEventsAsync_returns_zero_when_the_engine_call_fails()
    {
        _engine.Setup(e => e.GetPendingEventsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<EngineEvent>>.Failure(
                AppError.ServiceUnavailable(ErrorCodes.WhatsAppEngineUnavailable, "down")));

        var processed = await _processor.ProcessPendingEventsAsync(10, default);

        processed.Should().Be(0);
        _instances.Verify(i => i.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
