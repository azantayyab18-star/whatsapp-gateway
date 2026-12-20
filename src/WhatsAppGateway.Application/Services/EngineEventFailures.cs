namespace WhatsAppGateway.Application.Services;

// The single polling worker owns this state across successive scopes.
public sealed class EngineEventFailures
{
    private string? _id;
    private int _attempts;

    public bool ShouldDiscard(string id)
    {
        if (_id != id)
        {
            _id = id;
            _attempts = 0;
        }

        return ++_attempts >= 5;
    }

    public void Clear(string id)
    {
        if (_id == id)
        {
            _id = null;
            _attempts = 0;
        }
    }
}
