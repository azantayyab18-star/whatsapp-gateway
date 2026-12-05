using FluentValidation;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Validators;

public class CreateInstanceRequestValidator : AbstractValidator<CreateInstanceRequest>
{
    public CreateInstanceRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .MaximumLength(100)
            .Matches("^[a-zA-Z0-9_-]+$")
            .WithMessage("Name may only contain letters, numbers, hyphens and underscores.");
    }
}
