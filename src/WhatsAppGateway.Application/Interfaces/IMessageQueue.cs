namespace WhatsAppGateway.Application.Interfaces;

// Abstraction over the outbound message queue so the initial Postgres-backed
// implementation can be swapped for Redis (or anything else) later without
// touching MessageService or the controllers.
public interface IMessageQueue
{
    Task EnqueueAsync(Guid messageId, CancellationToken ct);
}
