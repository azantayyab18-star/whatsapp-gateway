namespace WhatsAppGateway.Infrastructure.Configuration;

public class WhatsAppEngineOptions
{
    public const string SectionName = "WhatsAppEngine";

    // Internal-only base URL, e.g. http://whatsapp-engine:8081 inside the Docker network.
    // This must never be exposed publicly — see docker-compose.yml, where the engine
    // service has no published host port.
    public string BaseUrl { get; set; } = "http://whatsapp-engine:8081";
    public int TimeoutSeconds { get; set; } = 15;
}
