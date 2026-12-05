using FluentValidation;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Validators;

public class SendMediaRequestValidator : AbstractValidator<SendMediaRequest>
{
    private static readonly string[] AllowedSchemes = { "https" };

    public SendMediaRequestValidator()
    {
        RuleFor(x => x.To)
            .NotEmpty()
            .Matches(@"^\d{8,15}$");

        RuleFor(x => x.MediaUrl)
            .NotEmpty()
            .Must(BeAnAllowedUrl)
            .WithMessage("mediaUrl must be an https:// URL. Arbitrary filesystem paths are not accepted.");

        RuleFor(x => x.Caption).MaximumLength(1024);
        RuleFor(x => x.FileName).MaximumLength(255);
        RuleFor(x => x.MimeType).MaximumLength(255);

        // Phase 8, Step 2 — matches MessageConfiguration's column length.
        RuleFor(x => x.ClientMessageId).MaximumLength(255);
    }

    private static bool BeAnAllowedUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return AllowedSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase);
        // NOTE: scheme + shape validation only. The Infrastructure layer that actually
        // fetches the URL is responsible for SSRF protection (resolving and rejecting
        // private/loopback/link-local IP ranges) before making the outbound request.
    }
}
