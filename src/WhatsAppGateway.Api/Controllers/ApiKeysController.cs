using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using WhatsAppGateway.Api.Middleware;
using WhatsAppGateway.Application.Configuration;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Api.Authentication;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/api-keys")]
public class ApiKeysController : TenantController
{
    private readonly IApiKeyService _apiKeyService;
    private readonly GatewayDbContext _db;
    private readonly IApiKeySecretProtector _protector;
    private readonly IPasswordHashingService _passwords;
    private readonly ApiKeyOptions _options;

    public ApiKeysController(IApiKeyService apiKeyService, GatewayDbContext db, IApiKeySecretProtector protector,
        IPasswordHashingService passwords, ApiKeyOptions options)
    {
        _apiKeyService = apiKeyService;
        _db = db;
        _protector = protector;
        _passwords = passwords;
        _options = options;
    }

    [HttpPost]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Create([FromBody] CreateApiKeyRequest request, CancellationToken ct)
    {
        if (UserId == Guid.Empty && request.InstanceId is null)
        {
            return (await _apiKeyService.CreateAsync(UserId, request, ct)).ToActionResult(201);
        }
        if (User.HasClaim(claim => claim.Type == ApiKeyAuthenticationHandler.KeyIdClaim))
        {
            return ToError(AppError.Forbidden("Sign in to create an instance key."));
        }

        var instanceId = request.InstanceId;
        if (instanceId is null)
        {
            var owned = await _db.Instances.Where(i => i.UserId == UserId).Select(i => i.Id).Take(2).ToListAsync(ct);
            if (owned.Count != 1)
            {
                return ToError(AppError.BadRequest(ErrorCodes.ValidationFailed, "Choose an instance."));
            }
            instanceId = owned[0];
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var instance = await _db.Instances.FromSqlInterpolated(
                $"""SELECT * FROM "Instances" WHERE "UserId" = {UserId} AND "Id" = {instanceId} FOR UPDATE""")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (instance is null)
        {
            return ToError(AppError.NotFound(ErrorCodes.InstanceNotFound, "Instance was not found."));
        }

        var now = DateTime.UtcNow;
        var count = await _db.ApiKeys.CountAsync(k =>
            k.InstanceId == instanceId && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now), ct);
        if (count >= 2)
        {
            return ToError(AppError.Conflict(ErrorCodes.InstanceKeyLimitReached, "An instance can have two active keys."));
        }

        var result = await _apiKeyService.CreateAsync(UserId, request with { InstanceId = instanceId }, ct);
        if (!result.IsSuccess)
        {
            return result.ToActionResult();
        }

        if (_options.AllowReveal)
        {
            var created = result.Value!;
            var key = await _db.ApiKeys.FindAsync([created.Id], ct);
            key!.ProtectedKey = _protector.Protect(created.Id, created.PlaintextKey);
            await _db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return result.ToActionResult(201);
    }

    public sealed record RevealRequest(string? Password);

    [HttpPost("{id:guid}/reveal")]
    [EnableRateLimiting(GatewayRateLimiting.KeyReveal)]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Reveal(Guid id, [FromBody] RevealRequest request, CancellationToken ct)
    {
        if (!_options.AllowReveal) return RevealUnavailable();

        var user = await _db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == UserId && u.IsActive, ct);
        var password = request.Password ?? "";
        // Perform one password hash even when no usable account or password exists.
        if (user is null || string.IsNullOrEmpty(user.PasswordHash) || password.Length == 0)
        {
            _passwords.VerifyDummyPassword(password);
            return ToError(AppError.Forbidden("Current password required."));
        }
        if (!_passwords.VerifyPassword(user, password))
        {
            return ToError(AppError.Forbidden("Current password required."));
        }

        var key = await _db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(k => k.Id == id && k.UserId == UserId, ct);
        if (key is null)
        {
            return ToError(AppError.NotFound(ErrorCodes.ApiKeyNotFound, "Key was not found."));
        }
        if (!key.IsActive || key.ProtectedKey is null)
        {
            return RevealUnavailable();
        }

        var secret = _protector.Unprotect(id, key.ProtectedKey, out _);
        return Ok(new { success = true, data = new { plaintextKey = secret } });
    }

    private static IActionResult RevealUnavailable() =>
        ToError(AppError.Conflict(ErrorCodes.KeyRevealUnavailable, "Create a new key if you need a copy of its secret."));

    private static IActionResult ToError(AppError error) => Result<bool>.Failure(error).ToActionResult();

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        (await _apiKeyService.ListAsync(UserId, ct)).ToActionResult();

    /// <summary>Revokes an API key. Revoking an already-revoked key succeeds as a no-op.</summary>
    [HttpPost("{id:guid}/revoke")]
    [ProducesResponseType(typeof(bool), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct) =>
        (await _apiKeyService.RevokeAsync(UserId, id, ct)).ToActionResult();
}
