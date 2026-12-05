using Microsoft.AspNetCore.Authentication;

namespace WhatsAppGateway.Api.Authentication;

public class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    public const string SchemeName = "ApiKey";
}
