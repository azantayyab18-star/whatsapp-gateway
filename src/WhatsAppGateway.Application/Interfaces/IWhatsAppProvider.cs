namespace WhatsAppGateway.Application.Interfaces;

// Marker/extension point described in the spec's "future official API support"
// phase. WhatsMeowProvider is the only implementation today; a CloudApiProvider
// can be added later. Kept intentionally separate from IWhatsAppEngine so the
// engine's whatsmeow-specific transport concerns (QR pairing, device sessions)
// don't leak into a future Cloud API provider that won't have them.
public interface IWhatsAppProvider
{
    string Name { get; }
    IWhatsAppEngine Engine { get; }
}
