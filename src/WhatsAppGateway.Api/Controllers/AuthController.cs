using Microsoft.AspNetCore.RateLimiting;
using WhatsAppGateway.Api.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController(IAuthService auth) : TenantController
{
    [HttpPost("register")]
    [EnableRateLimiting(GatewayRateLimiting.Registration)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct) =>
        (await auth.RegisterAsync(request, ct)).ToActionResult(201);

    [HttpPost("login")]
    [EnableRateLimiting(GatewayRateLimiting.LoginAndRefresh)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct) =>
        (await auth.LoginAsync(request, ct)).ToActionResult();

    [HttpPost("refresh")]
    [EnableRateLimiting(GatewayRateLimiting.LoginAndRefresh)]
    public async Task<IActionResult> Refresh(RefreshTokenRequest request, CancellationToken ct) =>
        (await auth.RefreshAsync(request, ct)).ToActionResult();

    [Authorize, HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct) =>
        (await auth.GetMeAsync(UserId, ct)).ToActionResult();

    [Authorize, HttpPost("logout")]
    public async Task<IActionResult> Logout(RefreshTokenRequest request, CancellationToken ct) =>
        (await auth.LogoutAsync(UserId, request, ct)).ToActionResult();
}
