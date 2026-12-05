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

    // Phase 7, Step 10/11 — pull-based read of events the engine has
    // produced since they were last dequeued (incoming messages today;
    // the shape supports future event types without an interface change).
    // Pull, not push, deliberately mirrors GetStatusAsync's existing
    // pull-on-read design (Phase 6): this simulated engine has no real
    // background event source to push from, and a push-based callback
    // would only be meaningful once a real, asynchronously-updating engine
    // exists behind this interface — noted there as a Phase 7+ item, built
    // here in the one form the current engine can actually support
    // honestly. `take` bounds how many events come back in one call; the
    // engine dequeues (removes) whatever it returns, so a caller must
    // persist before doing anything it can't afford to lose (see
    // IEngineEventProcessor).
    Task<Result<IReadOnlyList<EngineEvent>>> GetPendingEventsAsync(int take, CancellationToken ct);
}
