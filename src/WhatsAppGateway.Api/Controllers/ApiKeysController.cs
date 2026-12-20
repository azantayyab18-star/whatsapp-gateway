using Microsoft.AspNetCore.Authentication.JwtBearer;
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
    private readonly IWebhookSecretProtector _protector;

    public ApiKeysController(IApiKeyService apiKeyService, GatewayDbContext db, IWebhookSecretProtector protector)
    {
        _apiKeyService = apiKeyService;
        _db = db;
        _protector = protector;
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

        var created = result.Value!;
        var key = await _db.ApiKeys.FindAsync([created.Id], ct);
        key!.ProtectedKey = _protector.Protect(EnvelopePrefix(created.Id) + created.PlaintextKey);
        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result.ToActionResult(201);
    }

    [HttpPost("{id:guid}/reveal")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Reveal(Guid id, CancellationToken ct)
    {
        var key = await _db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(k => k.Id == id && k.UserId == UserId, ct);
        if (key is null)
        {
            return ToError(AppError.NotFound(ErrorCodes.ApiKeyNotFound, "Key was not found."));
        }
        if (!key.IsActive || key.ProtectedKey is null)
        {
            return ToError(AppError.Conflict(ErrorCodes.KeyRevealUnavailable, "Create a new key if you need a copy of its secret."));
        }

        var value = _protector.Unprotect(key.ProtectedKey);
        var prefix = EnvelopePrefix(id);
        if (!value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return ToError(AppError.Internal());
        }
        return Ok(new { success = true, data = new { plaintextKey = value[prefix.Length..] } });
    }

    private static string EnvelopePrefix(Guid id) => $"gateway-api-key:{id:N}:";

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
