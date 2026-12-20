namespace WhatsAppGateway.Application.Configuration;

public class AuthOptions
{
    public const string SectionName = "Auth";

    // A blank invite code disables invitation-only registration.
    public string InviteCode { get; set; } = string.Empty;
    public bool AllowOpenRegistration { get; set; }
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 14;
}
