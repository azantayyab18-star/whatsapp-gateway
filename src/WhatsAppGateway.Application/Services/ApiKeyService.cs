using WhatsAppGateway.Application.Configuration;
using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Services;

public class ApiKeyService : IApiKeyService
{
    private const int PrefixLength = 12;

    private readonly IApiKeyRepository _repository;
    private readonly IValidator<CreateApiKeyRequest> _createValidator;

    private readonly byte[] _hashKey;
    private readonly IAuditLogService _audit;
    private readonly bool _allowReveal;

    public ApiKeyService(IApiKeyRepository repository, IValidator<CreateApiKeyRequest> createValidator, ApiKeyOptions options, IAuditLogService audit)
    {
        _repository = repository;
        _audit = audit;
        _allowReveal = options.AllowReveal;
        _createValidator = createValidator;
        _hashKey = Encoding.UTF8.GetBytes(options.HashSecret);
    }

    public async Task<Result<CreateApiKeyResponse>> CreateAsync(
        Guid userId, CreateApiKeyRequest request, CancellationToken ct)
    {
        var validation = await _createValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        var (plaintextKey, prefix, secret) = GenerateKeyMaterial();
        var apiKey = new ApiKey
        {
            UserId = userId,
            InstanceId = request.InstanceId,
            Name = request.Name,
            KeyPrefix = prefix,
            KeyHash = Convert.ToHexString(Hash(Encoding.UTF8.GetBytes(secret))),
            ExpiresAt = request.ExpiresAt
        };

        await _repository.AddAsync(userId, apiKey, ct);
        await _audit.RecordAsync(userId, new("api-key.create", userId.ToString(), $"keyId={apiKey.Id} outcome=created"), ct);
        return Result<CreateApiKeyResponse>.Success(
            new CreateApiKeyResponse(apiKey.Id, apiKey.Name, plaintextKey, apiKey.CreatedAt, apiKey.ExpiresAt));
    }

    public async Task<Result<IReadOnlyList<ApiKeyDto>>> ListAsync(Guid userId, CancellationToken ct)
    {
        var keys = await _repository.GetAllAsync(userId, ct);
        return Result<IReadOnlyList<ApiKeyDto>>.Success(keys.Select(k =>
            new ApiKeyDto(k.Id, k.Name, k.KeyPrefix, k.CreatedAt, k.ExpiresAt, k.RevokedAt, k.InstanceId, _allowReveal && k.IsActive && k.ProtectedKey != null)).ToList());
    }

    public async Task<Result<bool>> RevokeAsync(Guid userId, Guid apiKeyId, CancellationToken ct)
    {
        var existing = await _repository.GetByIdAsync(userId, apiKeyId, ct);
        if (existing is null)
        {
            return AppError.NotFound(ErrorCodes.ApiKeyNotFound, $"API key '{apiKeyId}' was not found.");
        }

        var revokedJustNow = await _repository.RevokeAsync(userId, apiKeyId, ct);
        await _audit.RecordAsync(userId, new("api-key.revoke", userId.ToString(),
            $"keyId={apiKeyId} outcome={(revokedJustNow ? "revoked" : "already-revoked")}"), ct);
        return Result<bool>.Success(revokedJustNow);
    }

    public async Task<Result<ValidatedApiKey>> ValidateAsync(string presentedKey, CancellationToken ct)
    {
        var parts = presentedKey.Split('.', 2);
        if (parts.Length != 2)
        {
            return AppError.Unauthorized();
        }

        var (prefix, secret) = (parts[0], parts[1]);
        var candidates = await _repository.GetActiveByPrefixAsync(prefix, ct);
        var material = Encoding.UTF8.GetBytes(secret);
        var presentedHashBytes = Hash(material);
        var legacyHash = SHA256.HashData(material);

        foreach (var candidate in candidates)
        {
            var candidateHashBytes = Convert.FromHexString(candidate.KeyHash);
            if (CryptographicOperations.FixedTimeEquals(candidateHashBytes, presentedHashBytes))
            {
                return Result<ValidatedApiKey>.Success(new ValidatedApiKey(candidate.Id, candidate.UserId, candidate.InstanceId));
            }
            if (CryptographicOperations.FixedTimeEquals(candidateHashBytes, legacyHash) &&
                await _repository.UpgradeHashAsync(candidate.Id, candidate.KeyHash, Convert.ToHexString(presentedHashBytes), ct))
            {
                return Result<ValidatedApiKey>.Success(new ValidatedApiKey(candidate.Id, candidate.UserId, candidate.InstanceId));
            }
        }

        return AppError.Unauthorized();
    }

    private static (string PlaintextKey, string Prefix, string Secret) GenerateKeyMaterial()
    {
        var prefix = RandomToken(16)[..PrefixLength];
        var secret = RandomToken(32);
        return ($"{prefix}.{secret}", prefix, secret);
    }

    private static string RandomToken(int byteCount) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(byteCount))
            .Replace("+", "").Replace("/", "").Replace("=", "");

    private byte[] Hash(byte[] secret) => HMACSHA256.HashData(_hashKey, secret);
}
