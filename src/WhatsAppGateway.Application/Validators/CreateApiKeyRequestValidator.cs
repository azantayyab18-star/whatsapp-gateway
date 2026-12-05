using FluentValidation;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Validators;

public class CreateApiKeyRequestValidator : AbstractValidator<CreateApiKeyRequest>
{
    public CreateApiKeyRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(100); // matches ApiKeyConfiguration's Name column (Phase 2)

        RuleFor(x => x.ExpiresAt)
            .GreaterThan(DateTime.UtcNow)
            .When(x => x.ExpiresAt.HasValue)
            .WithMessage("expiresAt must be in the future.");
    }
}
