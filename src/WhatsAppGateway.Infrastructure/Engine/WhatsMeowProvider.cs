using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Infrastructure.Engine;

// Thin by design — IWhatsAppProvider exists as the swap point for a future
// second implementation (e.g. a CloudApiProvider talking to WhatsApp's
// official Business Cloud API instead of this Go engine); today there's
// only one, so this just exposes it under a name.
public class WhatsMeowProvider : IWhatsAppProvider
{
    public string Name => "whatsmeow";
    public IWhatsAppEngine Engine { get; }

    public WhatsMeowProvider(IWhatsAppEngine engine)
    {
        Engine = engine;
    }
}
