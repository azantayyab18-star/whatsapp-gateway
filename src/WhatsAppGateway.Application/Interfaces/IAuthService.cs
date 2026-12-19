using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IAuthService
{
    Task<Result<AuthResponse>> RegisterAsync(RegisterRequest request, CancellationToken ct);
    Task<Result<AuthResponse>> LoginAsync(LoginRequest request, CancellationToken ct);
    Task<Result<AuthResponse>> RefreshAsync(RefreshTokenRequest request, CancellationToken ct);
    Task<Result<bool>> LogoutAsync(Guid userId, RefreshTokenRequest request, CancellationToken ct);
    Task<Result<UserDto>> GetMeAsync(Guid userId, CancellationToken ct);
}
