using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

// The Application layer depends only on this interface, never on the Go/whatsmeow
// engine directly. Today's implementation (WhatsMeowEngineClient, in Infrastructure)
// talks to the Go internal HTTP API; a future Cloud API-backed implementation can
// be swapped in without touching anything above this layer. See IWhatsAppProvider
// for the higher-level abstraction this sits behind.
public interface IWhatsAppEngine
{
    Task<Result<EngineInstanceHandle>> CreateInstanceAsync(Guid instanceId, CancellationToken ct);
    Task<Result<bool>> ConnectAsync(Guid instanceId, CancellationToken ct);
    Task<Result<EngineQrResult>> GetQrAsync(Guid instanceId, CancellationToken ct);
    Task<Result<EngineStatusResult>> GetStatusAsync(Guid instanceId, CancellationToken ct);
    Task<Result<EngineSendResult>> SendTextAsync(Guid instanceId, string toJid, string text, CancellationToken ct);
    Task<Result<EngineSendResult>> SendMediaAsync(Guid instanceId, EngineSendMediaRequest request, CancellationToken ct);
    Task<Result<bool>> LogoutAsync(Guid instanceId, CancellationToken ct);

    Task<Result<IReadOnlyList<EngineEvent>>> GetPendingEventsAsync(int take, CancellationToken ct);
    Task<Result<bool>> AckEventsAsync(string upToId, CancellationToken ct);
}
