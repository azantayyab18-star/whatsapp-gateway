using System.Text.Json;
using Microsoft.Extensions.Logging;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Application.Services;

// Phase 7, Step 12 — persist first, dispatch webhooks second. An offline or
// slow webhook subscriber must never cost an incoming message: this class
// always creates the Message row before calling
// IWebhookService.DispatchEventAsync, and DispatchEventAsync itself only
// ever writes durable WebhookDelivery rows — the actual HTTP delivery (and
// its retries) is the background worker's job, entirely decoupled from
// this method returning.
public class EngineEventProcessor : IEngineEventProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IWhatsAppEngine _engine;
    private readonly IInstanceRepository _instances;
    private readonly IMessageRepository _messages;
    private readonly IWebhookService _webhooks;
    private readonly ILogger<EngineEventProcessor> _logger;
    private readonly EngineEventFailures _failures;
    private readonly IEngineEventTransaction _transaction;

    public EngineEventProcessor(
        IWhatsAppEngine engine,
        IInstanceRepository instances,
        IMessageRepository messages,
        IWebhookService webhooks,
        ILogger<EngineEventProcessor> logger,
        EngineEventFailures failures,
        IEngineEventTransaction transaction)
    {
        _engine = engine;
        _instances = instances;
        _messages = messages;
        _webhooks = webhooks;
        _logger = logger;
        _failures = failures;
        _transaction = transaction;
    }

    public async Task<int> ProcessPendingEventsAsync(int take, CancellationToken ct)
    {
        var pending = await _engine.GetPendingEventsAsync(take, ct);
        if (!pending.IsSuccess)
        {
            // Engine unreachable/misbehaving this poll — WhatsMeowEngineClient
            // already logged the underlying failure with appropriate detail;
            // the worker just tries again next interval (Step 13 recovery).
            return 0;
        }

        var processed = 0;
        string? upToId = null;
        foreach (var evt in pending.Value!)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Keep the message and its webhook deliveries atomic. A replay
                // must only see a duplicate once all of its work is durable.
                await _transaction.ExecuteAsync(() => ProcessEventAsync(evt, ct), ct);
                _failures.Clear(evt.Id);
                upToId = evt.Id;
                processed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (_failures.ShouldDiscard(evt.Id))
                {
                    _logger.LogError(ex, "Discarding engine event {EventId} after repeated failures", evt.Id);
                    upToId = evt.Id;
                }
                else
                {
                    _logger.LogWarning(ex, "Will retry engine event {EventId}", evt.Id);
                }

                // Never acknowledge a later event past a failed one.
                break;
            }
        }

        if (upToId is not null)
        {
            await _engine.AckEventsAsync(upToId, ct);
        }

        return processed;
    }

    private async Task ProcessEventAsync(EngineEvent evt, CancellationToken ct)
    {
        var owner = await _instances.GetUserIdByIdAsync(evt.InstanceId, ct);
        var instance = owner.HasValue ? await _instances.GetByIdAsync(owner.Value, evt.InstanceId, ct) : null;
        if (instance is null)
        {
            _logger.LogWarning(
                "Engine event {EventId} references unknown instance {InstanceId} — discarding",
                evt.Id, evt.InstanceId);
            return;
        }

        switch (evt.Type)
        {
            case "message.received":
                await HandleIncomingMessageAsync(instance, evt, ct);
                break;
            default:
                // Only message.received is implemented this phase (Step 10
                // asks for the abstraction, not every category up front —
                // "do not invent large amounts of unused functionality").
                // Future event types (instance.connected, message
                // acknowledgements, ...) can be added here without any
                // interface change.
                _logger.LogInformation(
                    "Ignoring unsupported engine event type {EventType} ({EventId})", evt.Type, evt.Id);
                break;
        }
    }

    private async Task HandleIncomingMessageAsync(Instance instance, EngineEvent evt, CancellationToken ct)
    {
        IncomingMessagePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<IncomingMessagePayload>(evt.PayloadJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Malformed message.received payload for event {EventId}", evt.Id);
            return;
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.MessageId) || string.IsNullOrWhiteSpace(payload.FromJid))
        {
            _logger.LogWarning("Incomplete message.received payload for event {EventId} — discarding", evt.Id);
            return;
        }

        // Idempotency (Step 9/12): the engine-assigned message id is the
        // natural dedup key for an inbound message. If GetPendingEventsAsync
        // is ever called twice for the same underlying event (e.g. a
        // process restart between dequeue and persist), this stops it
        // becoming two Message rows and two webhook fan-outs.
        var existing = await _messages.GetByExternalMessageIdAsync(instance.UserId, instance.Id, payload.MessageId, ct);
        if (existing is not null)
        {
            _logger.LogInformation(
                "Duplicate message.received for {MessageId} (event {EventId}) — already persisted, skipping",
                payload.MessageId, evt.Id);
            return;
        }

        var message = new Message
        {
            UserId = instance.UserId,
            InstanceId = instance.Id,
            RemoteJid = payload.FromJid,
            MessageType = ParseMessageType(payload.Type),
            Direction = MessageDirection.Inbound,
            Status = MessageStatus.Delivered,
            Body = payload.Text,
            ExternalMessageId = payload.MessageId,
            SentAt = evt.OccurredAt,
            DeliveredAt = evt.OccurredAt
        };

        await _messages.AddAsync(instance.UserId, message, ct);

        await _webhooks.DispatchEventAsync(
            instance.UserId,
            "message.received",
            instance.Id.ToString(),
            new
            {
                messageId = message.Id,
                instanceId = instance.Id,
                from = message.RemoteJid,
                type = message.MessageType.ToString(),
                text = message.Body,
                receivedAt = message.CreatedAt
            },
            ct);
    }

    private static MessageType ParseMessageType(string? type) =>
        Enum.TryParse<MessageType>(type, ignoreCase: true, out var parsed) ? parsed : MessageType.Text;

    private sealed record IncomingMessagePayload(string MessageId, string FromJid, string? Text, string? Type);
}
