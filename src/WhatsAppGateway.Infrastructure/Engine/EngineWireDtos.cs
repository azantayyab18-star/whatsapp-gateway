using System.Text.Json;

namespace WhatsAppGateway.Infrastructure.Engine;

// Mirrors the Go engine's internal/api/dtos.go exactly — the JSON wire
// format is the real contract between the two processes. Kept private to
// this project: the Application layer only ever sees the public
// EngineXxxResult/EngineXxxRequest DTOs (Application.DTOs.EngineDtos),
// which WhatsMeowEngineClient translates to/from these.

internal sealed record EngineErrorBody(string Error);

internal sealed record EngineQrBody(string QrCode, DateTime ExpiresAt, bool Ready, string? QrImage = null);

internal sealed record EngineStatusBody(string Status, string? PhoneNumber);

internal sealed record EngineSendTextBody(string ToJid, string Text);

internal sealed record EngineSendMediaBody(
    string ToJid, string? MediaUrl, string? Caption, string? FileName, string? MimeType, bool AsDocument);

internal sealed record EngineSendResponseBody(string ExternalMessageId, string Status);

// Mirrors the Go engine's internal/api/dtos.go eventResponse. Payload is
// left as raw JSON (JsonElement) here too — this client doesn't know or
// care what shape a given event type's payload has; EngineEventProcessor
// (Application) is what interprets it, per event Type.
internal sealed record EngineEventBody(string Id, Guid InstanceId, string Type, JsonElement Payload, DateTime OccurredAt);
