using FluentValidation;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Application.Services;

public class MessageService : IMessageService
{
    // Same doubling-backoff shape as WebhookDeliveryService, different
    // constants (message sends are more time-sensitive than webhook
    // deliveries — a shorter base delay and cap fit that better).
    private static readonly TimeSpan BaseDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(30);

    private readonly IMessageRepository _messages;
    private readonly IInstanceRepository _instances;
    private readonly IWhatsAppEngine _engine;
    private readonly IValidator<SendTextRequest> _textValidator;
    private readonly IValidator<SendMediaRequest> _mediaValidator;
    private readonly IWebhookService? _webhookService;

    // Step 4 — RetryPendingAsync's/ApplySendResultAsync's max-attempts
    // cutoff (no infinite retries), same defaulted-optional-parameter
    // pattern as WebhookDeliveryService's maxAttempts: existing 5/6-argument
    // constructions (MessageServiceTests) keep compiling unchanged.
    // Program.cs's factory registration supplies the real value from
    // MessageWorkerOptions.
    private readonly int _maxAttempts;

    // webhookService is optional/defaulted for the same reason as
    // InstanceService's — see that constructor's doc comment. Every
    // existing 5-argument construction (MessageServiceTests) keeps
    // compiling and behaving identically; Program.cs supplies the real
    // IWebhookService in production.
    public MessageService(
        IMessageRepository messages,
        IInstanceRepository instances,
        IWhatsAppEngine engine,
        IValidator<SendTextRequest> textValidator,
        IValidator<SendMediaRequest> mediaValidator,
        IWebhookService? webhookService = null,
        int maxAttempts = 5)
    {
        _messages = messages;
        _instances = instances;
        _engine = engine;
        _textValidator = textValidator;
        _mediaValidator = mediaValidator;
        _webhookService = webhookService;
        _maxAttempts = maxAttempts;
    }

    // Persists the message as Pending, then actually calls IWhatsAppEngine
    // (Phase 6) — the message is only marked Sent once the engine confirms
    // it, matching Step 7's rule exactly. On engine failure the record
    // still exists (Status=Failed or Queued, ErrorMessage set) rather than
    // vanishing or leaving the caller with no record of the attempt; the
    // HTTP layer still returns 201, since the *record* was created
    // successfully even when the send itself failed — Status is what
    // tells the real story.
    //
    // The first attempt stays synchronous (Phase 8, Step 3 — "do not
    // automatically rewrite everything"; the existing send-and-respond
    // behavior is preserved exactly for the success and permanent-failure
    // cases). Only a *transient* engine failure schedules a retry
    // (Status=Queued) for MessageProcessingWorker to pick up later — see
    // ApplySendResultAsync.
    //
    // Idempotency (Step 2): if request.ClientMessageId is supplied and
    // matches a message already persisted for this instance, that existing
    // message is returned as-is and nothing is sent again — checked before
    // the connectivity check, since a replay's correctness must not depend
    // on the instance's *current* connection state (see the inline comment
    // below). Race-safety against two concurrent identical requests comes
    // from the database's unique constraint via TryAddAsync, not from this
    // check alone.
    public async Task<Result<SendMessageResponse>> SendTextAsync(
        Guid userId, Guid instanceId, SendTextRequest request, CancellationToken ct)
    {
        var validation = await _textValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.MessageInvalid, validation.ToString());
        }

        var instance = await _instances.GetByIdAsync(userId, instanceId, ct);
        if (instance is null)
        {
            return AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
        }

        var replay = await FindIdempotentReplayAsync(userId, instanceId, request.ClientMessageId, ct);
        if (replay is not null)
        {
            return Result<SendMessageResponse>.Success(replay);
        }

        if (request.ScheduledAt <= DateTimeOffset.UtcNow)
        {
            return AppError.BadRequest(ErrorCodes.MessageInvalid, "Choose a future delivery time.");
        }
        if (request.ScheduledAt is null && instance.Status != InstanceStatus.Connected)
        {
            return AppError.BadRequest(ErrorCodes.InstanceNotConnected, $"Instance '{instanceId}' is not connected (status: {instance.Status}).");
        }

        var candidate = new Message
        {
            UserId = userId,
            InstanceId = instanceId,
            RemoteJid = request.To,
            MessageType = MessageType.Text,
            Direction = MessageDirection.Outbound,
            NextAttemptAt = request.ScheduledAt?.UtcDateTime,
            Status = request.ScheduledAt.HasValue ? MessageStatus.Queued : MessageStatus.Pending,
            Body = request.Text
        };

        var message = await PersistOrYieldToRaceWinnerAsync(userId, instanceId, request.ClientMessageId, candidate, ct);
        if (request.ScheduledAt.HasValue || !ReferenceEquals(message, candidate))
        {
            // Scheduled messages belong to the worker. A replay uses its existing row.
            return Result<SendMessageResponse>.Success(
                new SendMessageResponse(true, message.Id, message.Status.ToString()));
        }

        var sendResult = await _engine.SendTextAsync(instanceId, request.To, request.Text, ct);
        await ApplySendResultAsync(userId, message, sendResult, ct);

        return Result<SendMessageResponse>.Success(new SendMessageResponse(true, message.Id, message.Status.ToString()));
    }

    public async Task<Result<SendMessageResponse>> SendMediaAsync(
        Guid userId, Guid instanceId, SendMediaRequest request, CancellationToken ct) =>
        await SendMediaLikeAsync(userId, instanceId, request, MessageType.Image, asDocument: false, ct);

    public async Task<Result<SendMessageResponse>> SendDocumentAsync(
        Guid userId, Guid instanceId, SendMediaRequest request, CancellationToken ct) =>
        await SendMediaLikeAsync(userId, instanceId, request, MessageType.Document, asDocument: true, ct);

    private async Task<Result<SendMessageResponse>> SendMediaLikeAsync(
        Guid userId, Guid instanceId, SendMediaRequest request, MessageType messageType, bool asDocument, CancellationToken ct)
    {
        var validation = await _mediaValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.MediaInvalid, validation.ToString());
        }

        var instance = await _instances.GetByIdAsync(userId, instanceId, ct);
        if (instance is null)
        {
            return AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
        }

        var replay = await FindIdempotentReplayAsync(userId, instanceId, request.ClientMessageId, ct);
        if (replay is not null)
        {
            return Result<SendMessageResponse>.Success(replay);
        }

        if (request.ScheduledAt <= DateTimeOffset.UtcNow)
        {
            return AppError.BadRequest(ErrorCodes.MessageInvalid, "Choose a future delivery time.");
        }
        if (request.ScheduledAt is null && instance.Status != InstanceStatus.Connected)
        {
            return AppError.BadRequest(ErrorCodes.InstanceNotConnected, $"Instance '{instanceId}' is not connected (status: {instance.Status}).");
        }

        var candidate = new Message
        {
            UserId = userId,
            InstanceId = instanceId,
            RemoteJid = request.To,
            MessageType = messageType,
            Direction = MessageDirection.Outbound,
            NextAttemptAt = request.ScheduledAt?.UtcDateTime,
            Status = request.ScheduledAt.HasValue ? MessageStatus.Queued : MessageStatus.Pending,
            Body = request.Caption,
            MediaUrl = request.MediaUrl,
            FileName = request.FileName,
            MimeType = request.MimeType
        };

        var message = await PersistOrYieldToRaceWinnerAsync(userId, instanceId, request.ClientMessageId, candidate, ct);
        if (request.ScheduledAt.HasValue || !ReferenceEquals(message, candidate))
        {
            return Result<SendMessageResponse>.Success(
                new SendMessageResponse(true, message.Id, message.Status.ToString()));
        }

        var engineRequest = new EngineSendMediaRequest(
            request.To, request.MediaUrl, request.Caption, request.FileName, request.MimeType, asDocument);
        var sendResult = await _engine.SendMediaAsync(instanceId, engineRequest, ct);
        await ApplySendResultAsync(userId, message, sendResult, ct);

        return Result<SendMessageResponse>.Success(new SendMessageResponse(true, message.Id, message.Status.ToString()));
    }

    public async Task<Result<MessageDto>> GetAsync(Guid userId, Guid messageId, CancellationToken ct)
    {
        var message = await _messages.GetByIdAsync(userId, messageId, ct);
        return message is null
            ? AppError.NotFound(ErrorCodes.MessageNotFound, $"Message '{messageId}' was not found.")
            : Result<MessageDto>.Success(ToDto(message));
    }

    public async Task<Result<IReadOnlyList<MessageDto>>> GetByInstanceAsync(
        Guid userId, Guid instanceId, int skip, int take, CancellationToken ct)
    {
        var instance = await _instances.GetByIdAsync(userId, instanceId, ct);
        if (instance is null)
        {
            return AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
        }

        var messages = await _messages.GetByInstanceAsync(userId, instanceId, skip, take, ct);
        return Result<IReadOnlyList<MessageDto>>.Success(messages.Select(ToDto).ToList());
    }

    // Called by MessageProcessingWorker once per message it has safely
    // claimed (Status was Queued and due) — see IMessageService.RetryPendingAsync's
    // doc comment for why this re-fetches by id rather than taking the
    // worker's already-claimed entity directly.
    public async Task RetryPendingAsync(Guid userId, Guid messageId, CancellationToken ct)
    {
        var message = await _messages.GetByIdAsync(userId, messageId, ct);
        if (message is null || message.Status != MessageStatus.Queued || message.NextAttemptAt > DateTime.UtcNow)
        {
            // Claimed row vanished between the worker's claim and this call
            // (shouldn't happen under normal operation — nothing deletes
            // Messages — but there's nothing meaningful to do if it did).
            return;
        }

        var instance = await _instances.GetByIdAsync(userId, message.InstanceId, ct);
        // An unattempted scheduled send uses the live engine status, even if the
        // phone finished pairing after the dashboard was closed.
        if (instance is null || (message.AttemptCount > 0 && instance.Status != InstanceStatus.Connected))
        {
            // The instance's connectivity may have changed since the
            // original attempt (Step 7) — re-verified here rather than
            // assumed still true. Not an IWhatsAppEngine call, but treated
            // through the exact same terminal/retry state machine
            // (ApplySendResultAsync) via a synthesized, explicitly
            // non-transient AppError, so the lease-clearing and status
            // transition logic isn't duplicated.
            var reason = instance is null
                ? "Instance no longer exists."
                : $"Instance is not connected (status: {instance.Status}).";
            await ApplySendResultAsync(userId, message, AppError.BadRequest(ErrorCodes.InstanceNotConnected, reason), ct);
            return;
        }

        var sendResult = message.MessageType == MessageType.Text
            ? await _engine.SendTextAsync(message.InstanceId, message.RemoteJid, message.Body ?? string.Empty, ct)
            : await _engine.SendMediaAsync(
                message.InstanceId,
                new EngineSendMediaRequest(
                    message.RemoteJid, message.MediaUrl, message.Body, message.FileName, message.MimeType,
                    message.MessageType == MessageType.Document),
                ct);

        await ApplySendResultAsync(userId, message, sendResult, ct);
    }

    // Shared by SendTextAsync/SendMediaLikeAsync: null means "go ahead"
    // (no existing message for this idempotency key), non-null is the
    // already-persisted message's response to return immediately.
    private async Task<SendMessageResponse?> FindIdempotentReplayAsync(
        Guid userId, Guid instanceId, string? clientMessageId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clientMessageId))
        {
            return null;
        }

        var existing = await _messages.GetByClientMessageIdAsync(userId, instanceId, clientMessageId, ct);
        return existing is null ? null : new SendMessageResponse(true, existing.Id, existing.Status.ToString());
    }

    // Shared by SendTextAsync/SendMediaLikeAsync, called only once
    // FindIdempotentReplayAsync has already confirmed this isn't a replay
    // of an existing message. Persists `candidate`, unless a concurrent
    // request carrying the identical idempotency key wins the race between
    // that check and this insert (Step 2's "concurrent duplicate requests
    // must also be safe") — in which case this returns THAT winning
    // message instead, and `candidate` itself was never persisted. Callers
    // distinguish the two outcomes with ReferenceEquals(result, candidate).
    private async Task<Message> PersistOrYieldToRaceWinnerAsync(
        Guid userId, Guid instanceId, string? clientMessageId, Message candidate, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(clientMessageId) ? null : clientMessageId;
        candidate.ClientMessageId = key;

        if (await _messages.TryAddAsync(userId, candidate, ct))
        {
            return candidate;
        }

        // key can't be null here — TryAddAsync only ever returns false via
        // the ClientMessageId unique constraint, which a null key never
        // triggers (see MessageConfiguration's filtered index).
        var winner = await _messages.GetByClientMessageIdAsync(userId, instanceId, key!, ct);
        return winner ?? candidate; // defensive fallback; should be unreachable
    }

    // Step 4/6 — the single place that decides a message's outcome after
    // an actual engine send attempt (whether that attempt happened inside
    // the original synchronous request, or later inside RetryPendingAsync)
    // and always clears the worker's processing lease (LockedAt/LockedBy),
    // mirroring WebhookDeliveryService.RecordAttemptResultAsync's identical
    // rule: whatever the outcome, a claim must never be left locked
    // (Step 6's recovery requirement) — clearing it here, unconditionally,
    // is what guarantees that regardless of which branch below runs.
    private async Task ApplySendResultAsync(Guid userId, Message message, Result<EngineSendResult> sendResult, CancellationToken ct)
    {
        message.LockedAt = null;
        message.LockedBy = null;

        if (sendResult.IsSuccess)
        {
            message.Status = MessageStatus.Sent;
            message.SentAt = DateTime.UtcNow;
            message.ExternalMessageId = sendResult.Value!.ExternalMessageId;
            message.ErrorMessage = null;
            message.NextAttemptAt = null;
        }
        else
        {
            message.AttemptCount++;
            message.ErrorMessage = sendResult.Error!.Message;

            // Step 4/10 — only WhatsAppEngineUnavailable is transient/worth
            // retrying (see WhatsMeowEngineClient's error mapping);
            // EngineSessionNotFound/EngineInstanceNotConnected/
            // EngineRequestRejected/InstanceNotConnected (this service's own
            // pre-send check, reused by RetryPendingAsync) all mean
            // resending the identical request won't produce a different
            // outcome — "do NOT blindly retry: invalid recipient, invalid
            // request, permanent validation errors, explicitly rejected
            // messages."
            var isTransient = sendResult.Error!.Code == ErrorCodes.WhatsAppEngineUnavailable;

            if (isTransient && message.AttemptCount < _maxAttempts)
            {
                message.Status = MessageStatus.Queued;
                message.NextAttemptAt = DateTime.UtcNow.Add(ComputeBackoff(message.AttemptCount));
            }
            else
            {
                // Terminal — either a permanent failure (no point retrying
                // at all) or a transient one that has exhausted
                // _maxAttempts (Step 4 — "avoid infinite retry loops").
                message.Status = MessageStatus.Failed;
                message.NextAttemptAt = null;
            }
        }

        await _messages.UpdateAsync(userId, message, ct);

        // Step 10 — "outgoing message status" is one of the listed event
        // categories; message.sent is the one this synchronous engine can
        // actually produce today (a real send acknowledgement). Not
        // dispatched on failure/retry-scheduling: there's no
        // "message.failed"/"message.queued" in
        // RegisterWebhookRequestValidator's event whitelist, and inventing
        // one wasn't asked for — instance.error already covers engine-level
        // failures a subscriber would want to know about.
        if (sendResult.IsSuccess)
        {
            await (_webhookService?.DispatchEventAsync(
                userId,
                "message.sent",
                message.InstanceId.ToString(),
                new
                {
                    messageId = message.Id,
                    instanceId = message.InstanceId,
                    to = message.RemoteJid,
                    type = message.MessageType.ToString(),
                    externalMessageId = message.ExternalMessageId,
                    sentAt = message.SentAt
                },
                ct) ?? Task.CompletedTask);
        }
    }

    private static TimeSpan ComputeBackoff(int attemptCount) => TimeSpan.FromSeconds(
        Math.Min(BaseDelay.TotalSeconds * Math.Pow(2, attemptCount - 1), MaxDelay.TotalSeconds));

    private static MessageDto ToDto(Message m) => new(
        m.Id, m.InstanceId, m.RemoteJid, m.MessageType.ToString(), m.Direction.ToString(), m.Status.ToString(),
        m.Body, m.MediaUrl, m.ExternalMessageId, m.ErrorMessage, m.CreatedAt, m.SentAt, m.DeliveredAt, m.ReadAt,
        m.ClientMessageId, m.AttemptCount, m.NextAttemptAt);
}
