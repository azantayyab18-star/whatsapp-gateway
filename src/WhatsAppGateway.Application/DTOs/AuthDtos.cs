namespace WhatsAppGateway.Application.DTOs;

public sealed record RegisterRequest(string Email, string Password, string DisplayName, string? InviteCode);
public sealed record LoginRequest(string Email, string Password);
public sealed record RefreshTokenRequest(string RefreshToken);

public sealed record UserDto(
    Guid Id,
    string Email,
    string DisplayName,
    bool IsEmailVerified,
    int DailyMessageLimit,
    int MaxInstances, bool IsAdmin);

public sealed record AccessTokenResult(string Token, DateTime ExpiresAt);

public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    UserDto User);
