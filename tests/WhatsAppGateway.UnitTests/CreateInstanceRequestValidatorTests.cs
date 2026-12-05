using FluentAssertions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Validators;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class CreateInstanceRequestValidatorTests
{
    private readonly CreateInstanceRequestValidator _validator = new();

    [Fact]
    public void Rejects_empty_name()
    {
        var result = _validator.Validate(new CreateInstanceRequest(""));
        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("bimbo_prod")]
    [InlineData("instance-001")]
    public void Accepts_valid_names(string name)
    {
        var result = _validator.Validate(new CreateInstanceRequest(name));
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Rejects_names_with_spaces_or_symbols()
    {
        var result = _validator.Validate(new CreateInstanceRequest("bad name!"));
        result.IsValid.Should().BeFalse();
    }
}
