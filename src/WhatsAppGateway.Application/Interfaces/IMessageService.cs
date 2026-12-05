using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IMessageService
{
    Task<Result<SendMessageResponse>> SendTextAsync(Guid instanceId, SendTextRequest request, CancellationToken ct);
    Task<Result<SendMessageResponse>> SendMediaAsync(Guid instanceId, SendMediaRequest request, CancellationToken ct);
    Task<Result<SendMessageResponse>> SendDocumentAsync(Guid instanceId, SendMediaRequest request, CancellationToken ct);

    // Added in Phase 4: Phase 1 defined only the send-side of this
    // interface. "Retrieve message" / "retrieve messages for an instance"
    // are explicitly in Phase 4's scope, so these are additive, not a
    // reinterpretation of what already existed.
    Task<Result<MessageDto>> GetAsync(Guid messageId, CancellationToken ct);
    Task<Result<IReadOnlyList<MessageDto>>> GetByInstanceAsync(Guid instanceId, int skip, int take, CancellationToken ct);

    // Phase 8, Step 3/4 — called by MessageProcessingWorker (Infrastructure)
    // for a message it has just safely claimed (see
    // IMessageRepository.ClaimDueForRetryAsync) — i.e. one whose *first*
    // send attempt already failed transiently and was scheduled for retry
    // (see ApplySendResultAsync's doc comment on why the very first attempt
    // stays synchronous, inside SendTextAsync/SendMediaAsync, rather than
    // this method). Re-verifies the instance is still connected (it may
    // have changed since the original attempt), then drives this specific
    // message through IWhatsAppEngine exactly like the original send did,
    // and applies the same success/retry/terminal-failure state machine.
    // Takes the message's id (re-fetches) rather than the caller's already-
    // claimed entity, matching this project's existing convention of
    // services operating on ids/DTOs rather than entities passed in from
    // outside the Application layer (see IWebhookDeliveryService.
    // RecordAttemptResultAsync for the equivalent precedent).
    Task RetryPendingAsync(Guid messageId, CancellationToken ct);
}
