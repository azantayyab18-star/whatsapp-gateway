using Microsoft.Extensions.Logging.Abstractions;
using FluentAssertions;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Application.Validators;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class MessageServiceTests
{
    private readonly Mock<IMessageRepository> _messages = new();
    private readonly Mock<IInstanceRepository> _instances = new();
    private readonly Mock<IWhatsAppEngine> _engine = new();
    private readonly MessageService _service;

    public MessageServiceTests()
    {
        _messages.Setup(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Message message, CancellationToken _) => Result<Message>.Success(message));

        _service = new MessageService(
            _messages.Object, _instances.Object, _engine.Object,
            new SendTextRequestValidator(), new SendMediaRequestValidator(), NullLogger<MessageService>.Instance);
    }

    private void SetConnectedInstance(Guid instanceId) =>
        _instances.Setup(r => r.GetByIdAsync(Guid.Empty, instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Instance { Id = instanceId, Name = "bimbo", Status = InstanceStatus.Connected });

    [Fact]
    public async Task SendTextAsync_marks_the_message_Sent_when_the_engine_confirms()
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        _engine.Setup(e => e.SendTextAsync(instanceId, "923001234567", "hello", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineSendResult>.Success(new EngineSendResult("SIMULATED-MSG:1", "sent")));

        MessageStatus? statusAtAddTime = null;
        _messages.Setup(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, Message, CancellationToken>((_, m, _) => statusAtAddTime = m.Status)
            .ReturnsAsync((Guid _, Message message, CancellationToken _) => Result<Message>.Success(message));

        var result = await _service.SendTextAsync(Guid.Empty, instanceId, new SendTextRequest("923001234567", "hello"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(nameof(MessageStatus.Sent));
        statusAtAddTime.Should().Be(MessageStatus.Pending, "the message must be persisted before the engine is ever called");
        _messages.Verify(r => r.AddOutboundWithinLimitAsync(Guid.Empty,
            It.Is<Message>(m => m.InstanceId == instanceId && m.Body == "hello"),
            It.IsAny<CancellationToken>()), Times.Once);
        _messages.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Message>(m => m.Status == MessageStatus.Sent && m.ExternalMessageId == "SIMULATED-MSG:1"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendTextAsync_returns_sent_when_webhook_dispatch_fails()
    {
        var id = Guid.NewGuid();
        SetConnectedInstance(id);
        _engine.Setup(e => e.SendTextAsync(id, "923001234567", "hello", default))
            .ReturnsAsync(Result<EngineSendResult>.Success(new EngineSendResult("wamid", "sent")));
        var webhooks = new Mock<IWebhookService>();
        webhooks.Setup(w => w.DispatchEventAsync(Guid.Empty, "message.sent", id.ToString(), It.IsAny<object>(), default))
            .ThrowsAsync(new InvalidOperationException("could not queue webhook"));
        var service = new MessageService(_messages.Object, _instances.Object, _engine.Object,
            new SendTextRequestValidator(), new SendMediaRequestValidator(), NullLogger<MessageService>.Instance,
            webhooks.Object);

        var result = await service.SendTextAsync(Guid.Empty, id, new SendTextRequest("923001234567", "hello"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("Sent", result.Value!.Status);
        webhooks.VerifyAll();
    }

    [Fact]
    public async Task Scheduled_text_waits_for_due_time_and_is_sent_by_the_worker()
    {
        var id = Guid.NewGuid();
        SetConnectedInstance(id);
        var due = DateTimeOffset.UtcNow.AddHours(1);
        Message? saved = null;
        _messages.Setup(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), default))
            .Callback<Guid, Message, CancellationToken>((_, m, _) => saved = m)
            .ReturnsAsync((Guid _, Message message, CancellationToken _) => Result<Message>.Success(message));
        await _service.SendTextAsync(Guid.Empty, id, new SendTextRequest("923001234567", "hello", ScheduledAt: due), default);
        Assert.NotNull(saved);
        Assert.Equal(MessageStatus.Queued, saved.Status);
        Assert.Equal(due.UtcDateTime, saved.NextAttemptAt);
        _messages.Setup(r => r.GetByIdAsync(Guid.Empty, saved.Id, default)).ReturnsAsync(saved);
        await _service.RetryPendingAsync(Guid.Empty, saved.Id, default);
        _engine.VerifyNoOtherCalls();

        saved.NextAttemptAt = DateTime.UtcNow;
        _engine.Setup(e => e.SendTextAsync(id, saved.RemoteJid, "hello", default))
            .ReturnsAsync(Result<EngineSendResult>.Success(new EngineSendResult("test", "sent")));
        await _service.RetryPendingAsync(Guid.Empty, saved.Id, default);
        Assert.Equal(MessageStatus.Sent, saved.Status);
        Assert.Null(saved.NextAttemptAt);
    }

    // --- Phase 8, Step 4: retry classification ---

    [Fact]
    public async Task SendTextAsync_a_transient_engine_failure_schedules_a_retry_instead_of_failing_immediately()
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        _engine.Setup(e => e.SendTextAsync(instanceId, "923001234567", "hello", It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(ErrorCodes.WhatsAppEngineUnavailable, "engine down"));

        var result = await _service.SendTextAsync(Guid.Empty, instanceId, new SendTextRequest("923001234567", "hello"), default);

        // The record was created successfully even though the first send
        // attempt failed — Status carries the real outcome, not the
        // HTTP-level result (still 201-shaped success).
        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(nameof(MessageStatus.Queued),
            "a transient engine failure (Step 4) must schedule a retry, not fail immediately");
        _messages.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Message>(m =>
                m.Status == MessageStatus.Queued &&
                m.AttemptCount == 1 &&
                m.NextAttemptAt != null &&
                m.ErrorMessage == "engine down" &&
                m.LockedAt == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(ErrorCodes.EngineSessionNotFound)]
    [InlineData(ErrorCodes.EngineInstanceNotConnected)]
    [InlineData(ErrorCodes.EngineRequestRejected)]
    public async Task SendTextAsync_a_permanent_engine_failure_fails_immediately_without_scheduling_a_retry(string errorCode)
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        _engine.Setup(e => e.SendTextAsync(instanceId, "923001234567", "hello", It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(errorCode, "rejected"));

        var result = await _service.SendTextAsync(Guid.Empty, instanceId, new SendTextRequest("923001234567", "hello"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(nameof(MessageStatus.Failed),
            "resending the identical request won't change this outcome, so it must not be scheduled for retry");
        _messages.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Message>(m => m.Status == MessageStatus.Failed && m.NextAttemptAt == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendTextAsync_a_transient_failure_at_the_configured_max_attempts_fails_immediately()
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        _engine.Setup(e => e.SendTextAsync(instanceId, "923001234567", "hello", It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(ErrorCodes.WhatsAppEngineUnavailable, "engine down"));

        // maxAttempts: 1 — the very first attempt already exhausts the
        // budget (Step 4 — no infinite retries).
        var service = new MessageService(
            _messages.Object, _instances.Object, _engine.Object,
            new SendTextRequestValidator(), new SendMediaRequestValidator(), NullLogger<MessageService>.Instance, maxAttempts: 1);

        var result = await service.SendTextAsync(Guid.Empty, instanceId, new SendTextRequest("923001234567", "hello"), default);

        result.Value!.Status.Should().Be(nameof(MessageStatus.Failed));
        _messages.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Message>(m => m.Status == MessageStatus.Failed && m.AttemptCount == 1 && m.NextAttemptAt == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // --- Phase 8, Step 2: idempotency ---

    [Fact]
    public async Task SendTextAsync_a_retry_with_the_same_ClientMessageId_returns_the_existing_message_without_sending_again()
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        var existing = new Message
        {
            InstanceId = instanceId, RemoteJid = "923001234567", Body = "hello",
            Status = MessageStatus.Sent, ClientMessageId = "order-42"
        };
        _messages.Setup(r => r.GetByClientMessageIdAsync(Guid.Empty, instanceId, "order-42", It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var result = await _service.SendTextAsync(Guid.Empty,
            instanceId, new SendTextRequest("923001234567", "hello", "order-42"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.MessageId.Should().Be(existing.Id);
        result.Value.Status.Should().Be(nameof(MessageStatus.Sent));
        _engine.Verify(e => e.SendTextAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _messages.Verify(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendTextAsync_an_idempotent_replay_is_returned_even_if_the_instance_is_now_disconnected()
    {
        // A replay must reflect what actually happened originally — it
        // isn't sending anything new, so today's connectivity is
        // irrelevant to it (see SendTextAsync's doc comment).
        var instanceId = Guid.NewGuid();
        _instances.Setup(r => r.GetByIdAsync(Guid.Empty, instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Instance { Id = instanceId, Name = "bimbo", Status = InstanceStatus.Disconnected });
        var existing = new Message
        {
            InstanceId = instanceId, RemoteJid = "923001234567", Status = MessageStatus.Sent, ClientMessageId = "order-42"
        };
        _messages.Setup(r => r.GetByClientMessageIdAsync(Guid.Empty, instanceId, "order-42", It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var result = await _service.SendTextAsync(Guid.Empty,
            instanceId, new SendTextRequest("923001234567", "hello", "order-42"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(nameof(MessageStatus.Sent));
    }

    [Fact]
    public async Task SendTextAsync_a_concurrent_duplicate_request_yields_to_the_race_winner_instead_of_sending_twice()
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        var winner = new Message
        {
            InstanceId = instanceId, RemoteJid = "923001234567", Status = MessageStatus.Sent, ClientMessageId = "order-42"
        };
        _messages.Setup(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Message>.Success(winner));

        var result = await _service.SendTextAsync(Guid.Empty,
            instanceId, new SendTextRequest("923001234567", "hello", "order-42"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.MessageId.Should().Be(winner.Id, "the race winner's message is the one that actually got sent");
        _engine.Verify(e => e.SendTextAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
            "this request lost the race — it must never call the engine for a message it never actually persisted");
    }

    [Fact]
    public async Task SendTextAsync_without_a_ClientMessageId_behaves_exactly_as_before_every_call_sends()
    {
        // Backward compatibility (Step 18) — omitting ClientMessageId keeps
        // existing callers' behavior completely unchanged: no idempotency
        // lookup, always a fresh send.
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        _engine.Setup(e => e.SendTextAsync(instanceId, "923001234567", "hello", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineSendResult>.Success(new EngineSendResult("SIMULATED-MSG:1", "sent")));

        await _service.SendTextAsync(Guid.Empty, instanceId, new SendTextRequest("923001234567", "hello"), default);
        await _service.SendTextAsync(Guid.Empty, instanceId, new SendTextRequest("923001234567", "hello"), default);

        _messages.Verify(r => r.GetByClientMessageIdAsync(Guid.Empty,
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _engine.Verify(e => e.SendTextAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SendTextAsync_returns_not_found_for_a_missing_instance()
    {
        _instances.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Instance?)null);

        var result = await _service.SendTextAsync(Guid.Empty, Guid.NewGuid(), new SendTextRequest("923001234567", "hello"), default);

        result.Error!.Code.Should().Be(ErrorCodes.InstanceNotFound);
        _messages.Verify(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
        _engine.Verify(e => e.SendTextAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendTextAsync_rejects_a_disconnected_instance_without_calling_the_engine()
    {
        _instances.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Instance { Name = "bimbo", Status = InstanceStatus.Disconnected });

        var result = await _service.SendTextAsync(Guid.Empty, Guid.NewGuid(), new SendTextRequest("923001234567", "hello"), default);

        result.Error!.Code.Should().Be(ErrorCodes.InstanceNotConnected);
        _messages.Verify(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
        _engine.Verify(e => e.SendTextAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendTextAsync_rejects_invalid_input_before_checking_the_instance()
    {
        var result = await _service.SendTextAsync(Guid.Empty, Guid.NewGuid(), new SendTextRequest("not-a-phone-number", "hi"), default);

        result.Error!.Code.Should().Be(ErrorCodes.MessageInvalid);
        _instances.Verify(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_returns_not_found_for_a_missing_message()
    {
        _messages.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Message?)null);

        var result = await _service.GetAsync(Guid.Empty, Guid.NewGuid(), default);

        result.Error!.Code.Should().Be(ErrorCodes.MessageNotFound);
    }

    [Fact]
    public async Task GetByInstanceAsync_maps_repository_results_to_dtos()
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        _messages.Setup(r => r.GetByInstanceAsync(Guid.Empty, instanceId, 0, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Message> { new() { InstanceId = instanceId, RemoteJid = "x", Body = "hi" } });

        var result = await _service.GetByInstanceAsync(Guid.Empty, instanceId, 0, 10, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().ContainSingle(m => m.Body == "hi");
    }

    // --- Phase 8, Step 3/4/7: RetryPendingAsync (called by MessageProcessingWorker) ---

    [Fact]
    public async Task RetryPendingAsync_sends_a_claimed_message_and_marks_it_Sent_on_success()
    {
        var instanceId = Guid.NewGuid();
        var message = new Message
        {
            InstanceId = instanceId, RemoteJid = "923001234567", Body = "hello",
            MessageType = MessageType.Text, Status = MessageStatus.Queued, AttemptCount = 1,
            LockedAt = DateTime.UtcNow, LockedBy = "worker-1"
        };
        _messages.Setup(r => r.GetByIdAsync(Guid.Empty, message.Id, It.IsAny<CancellationToken>())).ReturnsAsync(message);
        SetConnectedInstance(instanceId);
        _engine.Setup(e => e.SendTextAsync(instanceId, "923001234567", "hello", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineSendResult>.Success(new EngineSendResult("SIMULATED-MSG:2", "sent")));

        await _service.RetryPendingAsync(Guid.Empty, message.Id, default);

        _messages.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Message>(m =>
                m.Status == MessageStatus.Sent && m.LockedAt == null && m.LockedBy == null &&
                m.ExternalMessageId == "SIMULATED-MSG:2"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RetryPendingAsync_fails_immediately_without_calling_the_engine_when_the_instance_is_no_longer_connected()
    {
        var instanceId = Guid.NewGuid();
        var message = new Message
        {
            InstanceId = instanceId, RemoteJid = "923001234567", Body = "hello",
            MessageType = MessageType.Text, Status = MessageStatus.Queued, AttemptCount = 1,
            LockedAt = DateTime.UtcNow, LockedBy = "worker-1"
        };
        _messages.Setup(r => r.GetByIdAsync(Guid.Empty, message.Id, It.IsAny<CancellationToken>())).ReturnsAsync(message);
        _instances.Setup(r => r.GetByIdAsync(Guid.Empty, instanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Instance { Id = instanceId, Name = "bimbo", Status = InstanceStatus.Disconnected });

        await _service.RetryPendingAsync(Guid.Empty, message.Id, default);

        _engine.Verify(e => e.SendTextAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _messages.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Message>(m => m.Status == MessageStatus.Failed && m.LockedAt == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RetryPendingAsync_does_nothing_when_the_claimed_message_no_longer_exists()
    {
        _messages.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Message?)null);

        var act = async () => await _service.RetryPendingAsync(Guid.Empty, Guid.NewGuid(), default);

        await act.Should().NotThrowAsync();
        _messages.Verify(r => r.UpdateAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RetryPendingAsync_resends_media_with_the_original_file_name_and_mime_type()
    {
        var instanceId = Guid.NewGuid();
        var message = new Message
        {
            InstanceId = instanceId, RemoteJid = "923001234567", Body = "invoice",
            MediaUrl = "https://example.com/i.pdf", FileName = "invoice-42.pdf", MimeType = "application/pdf",
            MessageType = MessageType.Document, Status = MessageStatus.Queued, AttemptCount = 1
        };
        _messages.Setup(r => r.GetByIdAsync(Guid.Empty, message.Id, It.IsAny<CancellationToken>())).ReturnsAsync(message);
        SetConnectedInstance(instanceId);
        _engine.Setup(e => e.SendMediaAsync(instanceId, It.IsAny<EngineSendMediaRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineSendResult>.Success(new EngineSendResult("3EB0", "sent")));

        await _service.RetryPendingAsync(Guid.Empty, message.Id, default);

        _engine.Verify(e => e.SendMediaAsync(instanceId,
            It.Is<EngineSendMediaRequest>(r =>
                r.FileName == "invoice-42.pdf" && r.MimeType == "application/pdf" &&
                r.AsDocument && r.MediaUrl == "https://example.com/i.pdf" && r.Caption == "invoice"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendDocumentAsync_persists_file_name_and_mime_type_for_later_retries()
    {
        var instanceId = Guid.NewGuid();
        SetConnectedInstance(instanceId);
        _messages.Setup(r => r.AddOutboundWithinLimitAsync(Guid.Empty, It.IsAny<Message>(), It.IsAny<CancellationToken>())).ReturnsAsync((Guid _, Message message, CancellationToken _) => Result<Message>.Success(message));
        _engine.Setup(e => e.SendMediaAsync(instanceId, It.IsAny<EngineSendMediaRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineSendResult>.Success(new EngineSendResult("3EB0", "sent")));

        await _service.SendDocumentAsync(Guid.Empty, instanceId,
            new SendMediaRequest("923001234567", "https://example.com/i.pdf", null, "invoice-42.pdf", "application/pdf"), default);

        _messages.Verify(r => r.AddOutboundWithinLimitAsync(Guid.Empty,
            It.Is<Message>(m => m.FileName == "invoice-42.pdf" && m.MimeType == "application/pdf"),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}
