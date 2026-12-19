using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Authentication;

// Standard ASP.NET Core authentication-scheme pattern (not a competing
// ad-hoc middleware) — none existed before Phase 5. All validity logic
// (revoked/expired/active, hash comparison) lives in IApiKeyService
// (Phase 4) and is called exactly once here, not reimplemented.
public class ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationOptions>
{
    private const string HeaderName = "Authorization";
    private const string SchemePrefix = "Bearer ";

    private readonly IApiKeyService _apiKeyService;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<ApiKeyAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IApiKeyService apiKeyService)
        : base(options, logger, encoder)
    {
        _apiKeyService = apiKeyService;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var headerValues))
        {
            return AuthenticateResult.NoResult(); // no Authorization header at all — let [Authorize] produce the 401
        }

        var headerValue = headerValues.ToString();
        if (!headerValue.StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.Fail("Authorization header must be in the form: Bearer <api-key>.");
        }

        var presentedKey = headerValue[SchemePrefix.Length..].Trim();
        if (string.IsNullOrEmpty(presentedKey))
        {
            return AuthenticateResult.Fail("Missing API key.");
        }

        // NEVER log presentedKey here or anywhere downstream — it's the raw
        // secret. IApiKeyService.ValidateAsync only ever returns the key's
        // Id (Guid), never the secret or its hash, back to this handler.
        var result = await _apiKeyService.ValidateAsync(presentedKey, Context.RequestAborted);
        if (!result.IsSuccess)
        {
            return AuthenticateResult.Fail("Invalid, revoked, or expired API key.");
        }

        var claims = new[] { new Claim(ClaimTypes.NameIdentifier, result.Value!.UserId.ToString()) };
        var identity = new ClaimsIdentity(claims, ApiKeyAuthenticationOptions.SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, ApiKeyAuthenticationOptions.SchemeName);

        return AuthenticateResult.Success(ticket);
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.ContentType = "application/json";
        var body = new { success = false, error = new { code = ErrorCodes.Unauthorized, message = "Missing or invalid API key." } };
        return Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(body));
    }
}
