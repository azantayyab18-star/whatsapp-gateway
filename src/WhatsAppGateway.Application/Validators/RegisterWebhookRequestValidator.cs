using System.Net;
using FluentValidation;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Validators;

public class RegisterWebhookRequestValidator : AbstractValidator<RegisterWebhookRequest>
{
    private static readonly string[] ValidEvents =
    {
        "message.received", "message.sent", "message.delivered", "message.read",
        "instance.connected", "instance.disconnected", "instance.logged_out", "instance.error"
    };

    public RegisterWebhookRequestValidator()
    {
        RuleFor(x => x.Url)
            .NotEmpty()
            .Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == "https")
            .WithMessage("Webhook url must be an https:// URL.")
            // Phase 7, Step 20 — cheap, early SSRF rejection for the literal-IP
            // case (e.g. "https://169.254.169.254/"). Hostnames are checked
            // more robustly at delivery time (HttpWebhookDeliverySender,
            // after DNS resolution) — a validator shouldn't perform DNS I/O,
            // and a hostname's resolved address can change afterward anyway.
            .Must(NotTargetALiteralDisallowedAddress)
            .WithMessage("Webhook url must not target a private, loopback, or link-local address.");

        RuleFor(x => x.Events)
            .NotEmpty()
            .Must(events => events.All(e => ValidEvents.Contains(e)))
            .WithMessage($"events must be a subset of: {string.Join(", ", ValidEvents)}");

        RuleFor(x => x.Secret)
            .NotEmpty()
            .MinimumLength(16)
            .WithMessage("Webhook secret should be at least 16 characters.");
    }

    private static bool NotTargetALiteralDisallowedAddress(string u) =>
        !Uri.TryCreate(u, UriKind.Absolute, out var uri)
        || !IPAddress.TryParse(uri.Host, out var literalIp)
        || !SsrfGuard.IsDisallowedAddress(literalIp);
}
