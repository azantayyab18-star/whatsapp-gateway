using FluentValidation;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Validators;

public class SendTextRequestValidator : AbstractValidator<SendTextRequest>
{
    public SendTextRequestValidator()
    {
        RuleFor(x => x.To)
            .NotEmpty()
            // E.164-ish digits only, no leading +, matching the "923001234567" style from the API examples.
            .Matches(@"^\d{8,15}$")
            .WithMessage("Phone number must be digits only in international format, e.g. 923001234567.");

        RuleFor(x => x.Text)
            .NotEmpty()
            .MaximumLength(4096);

        RuleFor(x => x.ClientMessageId).MaximumLength(255);
    }
}
