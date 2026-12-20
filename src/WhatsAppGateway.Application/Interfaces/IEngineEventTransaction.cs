namespace WhatsAppGateway.Application.Interfaces;

public interface IEngineEventTransaction
{
    Task ExecuteAsync(Func<Task> persist, CancellationToken ct);
}
