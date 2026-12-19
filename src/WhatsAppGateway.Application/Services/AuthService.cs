using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using Microsoft.Extensions.Logging;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.Configuration;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Services;

public class AuthService : IAuthService
{
    private readonly IUserRepository _users;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IPasswordHashingService _passwords;
    private readonly IAuthTokenService _tokens;
    private readonly IValidator<RegisterRequest> _registerValidator;
    private readonly IValidator<LoginRequest> _loginValidator;
    private readonly IValidator<RefreshTokenRequest> _refreshValidator;
    private readonly AuthOptions _options;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        IUserRepository users,
        IRefreshTokenRepository refreshTokens,
        IPasswordHashingService passwords,
        IAuthTokenService tokens,
        IValidator<RegisterRequest> registerValidator,
        IValidator<LoginRequest> loginValidator,
        IValidator<RefreshTokenRequest> refreshValidator,
        AuthOptions options,
        ILogger<AuthService> logger)
    {
        _users = users;
        _refreshTokens = refreshTokens;
        _passwords = passwords;
        _tokens = tokens;
        _registerValidator = registerValidator;
        _loginValidator = loginValidator;
        _refreshValidator = refreshValidator;
        _options = options;
        _logger = logger;
    }

    public async Task<Result<AuthResponse>> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var validation = await _registerValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        if (!string.IsNullOrWhiteSpace(_options.InviteCode) && !SecretEquals(request.InviteCode ?? string.Empty, _options.InviteCode))
        {
            return AppError.BadRequest(ErrorCodes.InvalidInviteCode, "A valid invite code is required.");
        }

        var email = request.Email.Trim();
        var user = new User
        {
            Email = email,
            NormalizedEmail = NormalizeEmail(email),
            DisplayName = request.DisplayName.Trim(),
            IsEmailVerified = false,
            IsActive = true
        };
        user.PasswordHash = _passwords.HashPassword(user, request.Password);

        if (!await _users.TryAddAsync(user, ct))
        {
            return AppError.Conflict(ErrorCodes.EmailAlreadyRegistered, "An account with this email already exists.");
        }

        var session = CreateSession(user);
        await _refreshTokens.AddAsync(session.RefreshToken, ct);
        return Result<AuthResponse>.Success(session.Response);
    }

    public async Task<Result<AuthResponse>> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var validation = await _loginValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        var user = await _users.GetByNormalizedEmailAsync(NormalizeEmail(request.Email), ct);
        if (user is null || user.Id == Guid.Empty || !user.IsActive)
        {
            _passwords.VerifyDummyPassword(request.Password);
            return InvalidCredentials();
        }
        if (!_passwords.VerifyPassword(user, request.Password))
        {
            return InvalidCredentials();
        }

        user.LastLoginAt = DateTime.UtcNow;
        await _users.UpdateAsync(user, ct);

        var session = CreateSession(user);
        await _refreshTokens.AddAsync(session.RefreshToken, ct);
        _logger.LogInformation("User {UserId} logged in", user.Id);
        return Result<AuthResponse>.Success(session.Response);
    }

    public async Task<Result<AuthResponse>> RefreshAsync(RefreshTokenRequest request, CancellationToken ct)
    {
        var validation = await _refreshValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        var hash = HashToken(request.RefreshToken);
        var current = await _refreshTokens.GetByHashAsync(hash, ct);
        if (current?.WasRotated == true)
        {
            await _refreshTokens.RevokeAllForUserAsync(current.UserId, ct);
            return InvalidRefreshToken();
        }
        if (current is null || current.RevokedAt is not null || current.ExpiresAt <= DateTime.UtcNow)
        {
            return InvalidRefreshToken();
        }

        var user = await _users.GetByIdAsync(current.UserId, ct);
        if (user is null || !user.IsActive)
        {
            return InvalidRefreshToken();
        }

        var session = CreateSession(user);
        if (!await _refreshTokens.RotateAsync(current, session.RefreshToken, ct))
        {
            var latest = await _refreshTokens.GetByHashAsync(hash, ct);
            if (latest?.WasRotated == true)
            {
                await _refreshTokens.RevokeAllForUserAsync(latest.UserId, ct);
            }
            return InvalidRefreshToken();
        }

        return Result<AuthResponse>.Success(session.Response);
    }

    public async Task<Result<bool>> LogoutAsync(Guid userId, RefreshTokenRequest request, CancellationToken ct)
    {
        var validation = await _refreshValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        await _refreshTokens.RevokeAsync(userId, HashToken(request.RefreshToken), ct);
        return Result<bool>.Success(true);
    }

    public async Task<Result<UserDto>> GetMeAsync(Guid userId, CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(userId, ct);
        if (user is null || !user.IsActive)
        {
            return AppError.Unauthorized("The account is unavailable.");
        }

        return Result<UserDto>.Success(ToDto(user));
    }

    private (AuthResponse Response, RefreshToken RefreshToken) CreateSession(User user)
    {
        var accessToken = _tokens.CreateAccessToken(user);
        var plaintextRefreshToken = RandomNumberGenerator.GetHexString(96);
        var expiresAt = DateTime.UtcNow.AddDays(_options.RefreshTokenDays);
        var refreshToken = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = HashToken(plaintextRefreshToken),
            ExpiresAt = expiresAt
        };

        return (new AuthResponse(
            accessToken.Token,
            accessToken.ExpiresAt,
            plaintextRefreshToken,
            expiresAt,
            ToDto(user)), refreshToken);
    }

    private static UserDto ToDto(User user) => new(
        user.Id, user.Email, user.DisplayName, user.IsEmailVerified, user.DailyMessageLimit, user.MaxInstances, user.IsAdmin);

    private static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static bool SecretEquals(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(presented)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    private static Result<AuthResponse> InvalidCredentials() =>
        AppError.Unauthorized("Invalid email or password.");

    private static Result<AuthResponse> InvalidRefreshToken() =>
        new AppError(ErrorCodes.InvalidRefreshToken, "The refresh token is invalid, expired, or revoked.", 401);
}
